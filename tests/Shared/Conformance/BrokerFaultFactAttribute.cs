namespace redb.Route.Tests.Conformance;

/// <summary>
/// A fact of <see cref="ConnectorConformance{TStand}"/> that breaks the broker's container: skipped unless
/// <see cref="Variable"/> is set, as <c>tests/docker/run-fault-suite.sh</c> does. The release gate does not set it.
/// The test itself finds the container through the stand (<see cref="IConnectorStand.Fault"/>).
/// </summary>
public sealed class BrokerFaultFactAttribute : FactAttribute
{
    /// <summary>The variable a fault run sets.</summary>
    public const string Variable = "REDB_TEST_BROKER_FAULTS";

    /// <summary>Skips the fact outside a fault run.</summary>
    public BrokerFaultFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"{Variable} is not set: the test breaks the broker's container with docker. Not run by the release " +
                   "gate; run it by hand with tests/docker/run-fault-suite.sh before a release that touches the " +
                   "connector's connection handling.";
    }
}
