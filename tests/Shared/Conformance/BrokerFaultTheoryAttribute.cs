namespace redb.Route.Tests.Conformance;

/// <summary>
/// A theory that breaks the broker's container (<see cref="BrokerFault"/>): skipped unless the variable it names holds
/// the container's name. The release gate does not set it; such tests run by hand on a stand, with
/// <c>tests/docker/run-fault-suite.sh</c>, before a release that touches the connector's connection handling.
/// </summary>
internal sealed class BrokerFaultTheoryAttribute : TheoryAttribute
{
    /// <param name="containerVariable">The variable that names the broker's container.</param>
    public BrokerFaultTheoryAttribute(string containerVariable)
    {
        ContainerVariable = containerVariable;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(containerVariable)))
            Skip = $"{containerVariable} is not set: the test breaks the broker's container with docker. Not run by the " +
                   "release gate; run it by hand with tests/docker/run-fault-suite.sh before a release that touches the " +
                   "connector's connection handling.";
    }

    /// <summary>The variable that names the broker's container.</summary>
    public string ContainerVariable { get; }
}
