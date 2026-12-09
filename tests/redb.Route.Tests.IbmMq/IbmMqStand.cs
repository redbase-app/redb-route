using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.IbmMq;

/// <summary>
/// The IBM MQ stand: queue manager QM1 at localhost:1414 with the queues of <c>tests/docker/ibmmq/redb-tests.mqsc</c>,
/// reached through the MQI client of <see cref="IbmMqPoisonTests"/>. Its container, when
/// <see cref="ContainerVariable"/> names it, is broken with <see cref="BrokerFault"/>; the queue manager is ready when
/// the image's <c>chkmqhealthy</c> passes.
/// </summary>
public sealed class IbmMqStand : IConnectorStand
{
    /// <summary>The variable that names the IBM MQ container a test may restart.</summary>
    public const string ContainerVariable = "REDB_TEST_IBMMQ_CONTAINER";

    /// <summary>The stand of this process.</summary>
    public static IbmMqStand Instance { get; } = new();

    private IbmMqStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironment(ContainerVariable, "chkmqhealthy");

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <inheritdoc />
    public Task PutAsync(string destination, string body, CancellationToken ct = default)
        => Task.Run(() => IbmMqPoisonTests.Put(destination, body), ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
        => Task.Run<IReadOnlyList<string>>(() => IbmMqPoisonTests.Drain(destination, (int)wait.TotalMilliseconds), ct);
}
