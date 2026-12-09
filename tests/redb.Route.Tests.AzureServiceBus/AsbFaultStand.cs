using System.Text;
using Azure.Messaging.ServiceBus;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// The Service Bus stand of the fault runs: the emulator and its own SQL container, started by
/// <c>tests/docker/run-fault-suite.sh --broker servicebus</c> with the entities of <c>tests/docker/servicebus/Config.json</c>
/// (the emulator creates none on request), reached through Azure.Messaging.ServiceBus directly, not through the connector.
/// Both run with host networking: AMQP at localhost:5672 (the compose file publishes it at 5300 instead), SQL at 14330,
/// away from a SQL Server the host may run on 1433. Only the emulator's container is stopped and started; the SQL
/// container keeps the messages. The emulator image has no shell, so it is ready when it logs <see cref="ReadyLog"/>
/// after the fault.
/// </summary>
public sealed class AsbFaultStand : IConnectorStand
{
    /// <summary>The variable that names the emulator container a test may stop and restart.</summary>
    public const string ContainerVariable = "REDB_TEST_ASB_CONTAINER";

    /// <summary>The line the emulator logs once it serves AMQP.</summary>
    public const string ReadyLog = "Emulator Service is Successfully Up!";

    /// <summary>The connection string of the emulator.</summary>
    public const string ConnectionString =
        "Endpoint=sb://localhost:5672;SharedAccessKeyName=RootManageSharedAccessKey;" +
        "SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    /// <summary>The session every message put on a session queue carries.</summary>
    public const string Session = "fault-session";

    /// <summary>The stand of this process.</summary>
    public static AsbFaultStand Instance { get; } = new();

    private AsbFaultStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironmentWithReadyLog(ContainerVariable, ReadyLog);

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <summary>Whether <paramref name="queue"/> is a session queue of the stand's Config.json (its name says so).</summary>
    public static bool IsSessionQueue(string queue) => queue.Contains(".session", StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task PutAsync(string destination, string body, CancellationToken ct = default)
    {
        await using var client = new ServiceBusClient(ConnectionString);
        await using var sender = client.CreateSender(destination);
        var message = new ServiceBusMessage(Encoding.UTF8.GetBytes(body));
        if (IsSessionQueue(destination))
            message.SessionId = Session;
        await sender.SendMessageAsync(message, ct);
    }

    /// <summary>
    /// Takes what <paramref name="destination"/> holds. It locks and completes each message: a message the namespace
    /// hands over after the receive has timed out stays in the closing receiver's buffer, and in ReceiveAndDelete it
    /// would be gone with it; locked, it comes back when the lock ends.
    /// </summary>
    public async Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
    {
        await using var client = new ServiceBusClient(ConnectionString);
        var bodies = new List<string>();
        var (queue, subQueue) = destination.EndsWith("/$deadletterqueue", StringComparison.Ordinal)
            ? (destination[..^"/$deadletterqueue".Length], SubQueue.DeadLetter)
            : (destination, SubQueue.None);
        var options = new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock, SubQueue = subQueue };
        ServiceBusReceiver receiver;
        if (subQueue == SubQueue.None && IsSessionQueue(queue))
        {
            try
            {
                receiver = await client.AcceptSessionAsync(queue, Session,
                    new ServiceBusSessionReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock }, ct);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.SessionCannotBeLocked)
            {
                return bodies;
            }
        }
        else
        {
            receiver = client.CreateReceiver(queue, options);
        }

        await using (receiver)
        {
            var first = wait;
            while (true)
            {
                var batch = await receiver.ReceiveMessagesAsync(100, first, ct);
                if (batch.Count == 0)
                    return bodies;
                foreach (var message in batch)
                {
                    await receiver.CompleteMessageAsync(message, ct);
                    bodies.Add(message.Body.ToString());
                }
                first = TimeSpan.FromMilliseconds(500);
            }
        }
    }
}
