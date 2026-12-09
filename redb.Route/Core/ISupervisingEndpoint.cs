using Microsoft.Extensions.Logging;

namespace redb.Route.Core;

/// <summary>
/// An endpoint that takes connection supervisors into its health (<see cref="EndpointBase{TOptions}"/>), seen without its
/// options type, as <see cref="ConnectableProducer"/> sees its endpoint.
/// </summary>
internal interface ISupervisingEndpoint
{
    /// <summary>Creates a supervisor with the context's reconnect options and registers it.</summary>
    ConnectionSupervisor Supervise(string name, ILogger? logger);

    /// <summary>Removes a registered supervisor.</summary>
    void Unsupervise(ConnectionSupervisor supervisor);
}
