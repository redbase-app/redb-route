using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using MQTTnet;
using MQTTnet.Protocol;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.MqttNet;

/// <summary>
/// The MQTT stand: Mosquitto at localhost:11883 (anonymous, no persistence), reached through MQTTnet directly, not
/// through the connector. MQTT has no queue: <see cref="PutAsync"/> publishes at QoS 1 to a topic, and
/// <see cref="DrainAsync"/> returns what arrives on the topic while it listens. Its container, when
/// <see cref="ContainerVariable"/> names it, is broken with <see cref="BrokerFault"/>; the broker is ready when it
/// answers a subscription to its uptime topic.
/// </summary>
public sealed class MqttStand : IConnectorStand
{
    /// <summary>The variable that names the Mosquitto container a test may restart.</summary>
    public const string ContainerVariable = "REDB_TEST_MQTT_CONTAINER";

    private const string Host = "localhost";
    private const int Port = 11883;

    /// <summary>The stand of this process.</summary>
    public static MqttStand Instance { get; } = new();

    private MqttStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironment(ContainerVariable,
        "mosquitto_sub", "-h", Host, "-p", "11883", "-t", "$SYS/broker/uptime", "-C", "1", "-W", "3");

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <inheritdoc />
    public async Task PutAsync(string destination, string body, CancellationToken ct = default)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(Options(), ct);
        await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(destination).WithPayload(body)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        await client.DisconnectAsync(cancellationToken: ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
    {
        var bodies = new ConcurrentQueue<string>();
        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += args =>
        {
            bodies.Enqueue(Encoding.UTF8.GetString(args.ApplicationMessage.Payload.ToArray()));
            return Task.CompletedTask;
        };
        await client.ConnectAsync(Options(), ct);
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(destination, MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        await Task.Delay(wait, ct);
        await client.DisconnectAsync(cancellationToken: ct);
        return bodies.ToArray();
    }

    private static MqttClientOptions Options() => new MqttClientOptionsBuilder().WithTcpServer(Host, Port)
        .WithClientId($"stand-{Guid.NewGuid():N}").Build();
}
