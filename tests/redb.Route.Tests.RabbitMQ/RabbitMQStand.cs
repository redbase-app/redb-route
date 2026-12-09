using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// The RabbitMQ stand: a broker at localhost:5672 (admin/admin), reached through the broker's own .NET client. Its
/// container, when <see cref="ContainerVariable"/> names it, is broken with <see cref="BrokerFault"/>. The broker is
/// ready when it takes connections on its AMQP port; the readiness command runs the broker's CLI only once the broker
/// has written its Erlang cookie, because a CLI started as root before that writes the cookie itself, with an owner the
/// broker cannot read, and the broker stops with eacces.
/// </summary>
public sealed class RabbitMQStand : IConnectorStand
{
    /// <summary>The variable that names the RabbitMQ container a test may restart.</summary>
    public const string ContainerVariable = "REDB_TEST_RABBITMQ_CONTAINER";

    /// <summary>The stand of this process.</summary>
    public static RabbitMQStand Instance { get; } = new();

    private RabbitMQStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironment(ContainerVariable, "sh", "-c",
        "test -f /var/lib/rabbitmq/.erlang.cookie && rabbitmq-diagnostics -q check_port_connectivity");

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <summary>Opens a connection of the broker's own client, without recovery.</summary>
    public static Task<IConnection> ConnectAsync(CancellationToken ct = default)
        => new ConnectionFactory { HostName = "localhost", Port = 5672, UserName = "admin", Password = "admin" }
            .CreateConnectionAsync(ct);

    /// <summary>Whether <paramref name="queue"/> exists on the broker; <c>false</c> while the broker does not answer.</summary>
    public static async Task<bool> QueueExistsAsync(string queue, CancellationToken ct = default)
    {
        try
        {
            await using var connection = await ConnectAsync(ct);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await channel.QueueDeclarePassiveAsync(queue, ct);
            return true;
        }
        catch (Exception ex) when (ex is OperationInterruptedException or BrokerUnreachableException or IOException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task PutAsync(string destination, string body, CancellationToken ct = default)
    {
        await using var connection = await ConnectAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await channel.BasicPublishAsync("", destination, Encoding.UTF8.GetBytes(body), ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
    {
        await using var connection = await ConnectAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        var texts = new List<string>();
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            if (await channel.BasicGetAsync(destination, autoAck: true, ct) is { } message)
            {
                texts.Add(Encoding.UTF8.GetString(message.Body.Span));
                continue;
            }
            if (texts.Count > 0 || DateTime.UtcNow >= deadline)
                return texts;
            await Task.Delay(100, ct);
        }
    }
}
