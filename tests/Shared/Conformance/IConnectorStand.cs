namespace redb.Route.Tests.Conformance;

/// <summary>
/// The broker a connector's suite runs against, reached without the connector: a test puts raw messages in and reads
/// them out through the broker's own client, so what it checks does not depend on the code under test. When the
/// broker runs in a container the suite may break, <see cref="Fault"/> breaks it.
/// </summary>
public interface IConnectorStand
{
    /// <summary>
    /// Restarts and pauses the broker's container; <c>null</c> when no container is named, and the tests that need it
    /// are skipped (<see cref="BrokerFaultTheoryAttribute"/>).
    /// </summary>
    BrokerFault? Fault { get; }

    /// <summary>How long a test waits for the broker or the route to get somewhere: <see cref="BrokerFault.DefaultWait"/>.</summary>
    TimeSpan Wait { get; }

    /// <summary>Puts one text message on <paramref name="destination"/> with the broker's own client.</summary>
    Task PutAsync(string destination, string body, CancellationToken ct = default);

    /// <summary>
    /// Takes every message off <paramref name="destination"/> with the broker's own client and returns their texts;
    /// waits up to <paramref name="wait"/> for the first one.
    /// </summary>
    Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default);
}
