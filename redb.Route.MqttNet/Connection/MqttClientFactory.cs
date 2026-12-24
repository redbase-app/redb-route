using MQTTnet;

namespace redb.Route.MqttNet.Connection;

/// <summary>
/// Creates and manages <see cref="IMqttClient"/> instances.
/// </summary>
public interface IMqttClientFactory
{
    /// <summary>Creates a connected MQTT client from broker options.</summary>
    Task<IMqttClient> CreateConnectedClientAsync(
        MqttBrokerOptions options,
        string? clientIdOverride = null,
        CancellationToken ct = default);

    /// <summary>
    /// Creates a connected MQTT client whose messages go to <paramref name="onMessage"/> from the connect on. A kept
    /// session sends what it holds right after the connect: a handler attached later misses it, and MQTTnet acknowledges a
    /// message no handler takes. A factory that connects the client itself attaches the handler before the connect; the
    /// default attaches it after <see cref="CreateConnectedClientAsync(MqttBrokerOptions, string?, CancellationToken)"/>.
    /// </summary>
    async Task<IMqttClient> CreateConnectedClientAsync(
        MqttBrokerOptions options,
        string? clientIdOverride,
        Func<MqttApplicationMessageReceivedEventArgs, Task> onMessage,
        CancellationToken ct = default)
    {
        var client = await CreateConnectedClientAsync(options, clientIdOverride, ct).ConfigureAwait(false);
        client.ApplicationMessageReceivedAsync += onMessage;
        return client;
    }
}

/// <summary>
/// Default factory using MQTTnet's <see cref="MqttClientFactory"/>.
/// </summary>
internal sealed class DefaultMqttClientFactory : IMqttClientFactory
{
    /// <inheritdoc/>
    public async Task<IMqttClient> CreateConnectedClientAsync(
        MqttBrokerOptions options,
        string? clientIdOverride = null,
        CancellationToken ct = default)
    {
        var client = Create(options, clientIdOverride, out var mqttOptions);
        await client.ConnectAsync(mqttOptions, ct).ConfigureAwait(false);
        return client;
    }

    private static IMqttClient Create(MqttBrokerOptions options, string? clientIdOverride, out MqttClientOptions mqttOptions)
    {
        var factory = new MqttClientFactory();
        var client = factory.CreateMqttClient();

        var clientId = clientIdOverride
            ?? options.ClientId
            ?? $"redb-route-{Guid.NewGuid():N}";

        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(options.Server, options.Port)
            .WithClientId(clientId)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(options.KeepAlive))
            .WithCleanSession(options.CleanSession);

        // MQTT 5 (MQTTnet's default protocol): without the interval the session ends with the connection.
        if (options.SessionExpiryInterval > 0)
            builder.WithSessionExpiryInterval((uint)options.SessionExpiryInterval);

        if (options.Username != null)
            builder.WithCredentials(options.Username, options.Password);

        if (options.UseTls)
            builder.WithTlsOptions(o => { });

        mqttOptions = builder.Build();
        return client;
    }

    /// <inheritdoc/>
    public async Task<IMqttClient> CreateConnectedClientAsync(
        MqttBrokerOptions options,
        string? clientIdOverride,
        Func<MqttApplicationMessageReceivedEventArgs, Task> onMessage,
        CancellationToken ct = default)
    {
        var client = Create(options, clientIdOverride, out var mqttOptions);
        client.ApplicationMessageReceivedAsync += onMessage;
        try
        {
            await client.ConnectAsync(mqttOptions, ct).ConfigureAwait(false);
        }
        catch
        {
            client.ApplicationMessageReceivedAsync -= onMessage;
            client.Dispose();
            throw;
        }
        return client;
    }
}
