namespace redb.Route.Core;

/// <summary>What changed in a supervised connection.</summary>
public enum ConnectionEventKind
{
    /// <summary>The connection was lost.</summary>
    Lost,

    /// <summary>An attempt to restore it failed.</summary>
    AttemptFailed,

    /// <summary>It was restored.</summary>
    Restored,
}

/// <summary>
/// One change of a supervised connection: lost, a reconnect attempt failed, restored. A
/// <see cref="ConnectionSupervisor"/> reports it; the route context hands it to every
/// <see cref="Abstractions.IRouteLifecycleListener.OnConnectionEvent"/> and, as the events <c>ConnectionLost</c>,
/// <c>ReconnectFailed</c> and <c>ConnectionRestored</c>, to the routes that read <c>controlbus:notify</c>. Listeners get
/// it from a queue, after the change: what they do cannot hold up or break the reconnect.
/// </summary>
/// <param name="Kind">What changed.</param>
/// <param name="Connection">The supervisor's name: which connection or link.</param>
/// <param name="State">The state after the change.</param>
/// <param name="Error">The exception of the loss or of the failed attempt; <c>null</c> on <see cref="ConnectionEventKind.Restored"/>.</param>
/// <param name="Attempt">Failed attempts since the loss; 0 on <see cref="ConnectionEventKind.Lost"/>.</param>
/// <param name="NextDelay">Time until the next attempt; <c>null</c> on <see cref="ConnectionEventKind.Restored"/>.</param>
/// <param name="Outage">How long the connection has been lost; on <see cref="ConnectionEventKind.Restored"/>, how long it was.</param>
/// <param name="Reconnects">Losses this supervisor recovered from, this one included when restored.</param>
/// <param name="Time">When the change happened.</param>
public sealed record ConnectionEvent(
    ConnectionEventKind Kind,
    string Connection,
    ConnectionState State,
    Exception? Error,
    int Attempt,
    TimeSpan? NextDelay,
    TimeSpan Outage,
    long Reconnects,
    DateTimeOffset Time)
{
    /// <summary>The endpoint the connection belongs to, in its short form with secrets masked.</summary>
    public string Endpoint { get; init; } = string.Empty;

    /// <summary>The route that reads from the endpoint; <c>null</c> for a producer, or when several routes share it.</summary>
    public string? RouteId { get; init; }

    /// <summary>The message of <see cref="Error"/> with secrets masked, as the log and the health reason show it.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Receives the changes of a <see cref="ConnectionSupervisor"/>. <see cref="Post"/> is called on the thread that reported
/// the change, under the supervisor's lock, so the changes of one connection arrive in their order: it must return at
/// once, never throw and never call back into the supervisor.
/// </summary>
internal interface IConnectionEventSink
{
    /// <summary>Takes one change; returns at once.</summary>
    void Post(ConnectionEvent change);
}
