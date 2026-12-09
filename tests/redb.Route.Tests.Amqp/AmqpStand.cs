using Amqp;
using Amqp.Framing;
using redb.Route.Tests.Conformance;
using AmqpMessage = global::Amqp.Message;

namespace redb.Route.Tests.Amqp;

/// <summary>
/// The AMQP 1.0 stand: ActiveMQ Artemis at localhost:5673 (admin/admin), reached through AMQPNetLite directly, not
/// through the connector. Its container, when <see cref="ContainerVariable"/> names it, is broken with
/// <see cref="BrokerFault"/>; the broker is ready when its AMQP acceptor takes connections again.
/// </summary>
public sealed class AmqpStand : IConnectorStand
{
    /// <summary>The variable that names the Artemis container a test may restart.</summary>
    public const string ContainerVariable = "REDB_TEST_AMQP_CONTAINER";

    /// <summary>The broker's address for the stand's own client.</summary>
    public const string BrokerAddress = "amqp://admin:admin@localhost:5673";

    private static readonly global::Amqp.Types.Symbol QueueCapability = new("queue");

    /// <summary>The stand of this process.</summary>
    public static AmqpStand Instance { get; } = new();

    private AmqpStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironment(ContainerVariable, "nc", "-z", "localhost", "5673");

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <inheritdoc />
    public async Task PutAsync(string destination, string body, CancellationToken ct = default)
    {
        var connection = await Connection.Factory.CreateAsync(new Address(BrokerAddress)).WaitAsync(ct);
        try
        {
            var session = new Session(connection);
            var sender = new SenderLink(session, $"stand-sender-{Guid.NewGuid():N}",
                new Target { Address = destination, Capabilities = [QueueCapability] }, null);
            await sender.SendAsync(new AmqpMessage(body) { Properties = new Properties { MessageId = Guid.NewGuid().ToString("N") } });
            await sender.CloseAsync();
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
    {
        var bodies = new List<string>();
        var connection = await Connection.Factory.CreateAsync(new Address(BrokerAddress)).WaitAsync(ct);
        try
        {
            var session = new Session(connection);
            var receiver = new ReceiverLink(session, $"stand-receiver-{Guid.NewGuid():N}",
                new Source { Address = destination, Capabilities = [QueueCapability] }, null);
            var next = wait;
            while (await receiver.ReceiveAsync(next) is { } message)
            {
                receiver.Accept(message);
                bodies.Add(message.Body?.ToString() ?? "");
                next = TimeSpan.FromMilliseconds(500);
            }
            await receiver.CloseAsync();
        }
        finally
        {
            await connection.CloseAsync();
        }
        return bodies;
    }
}
