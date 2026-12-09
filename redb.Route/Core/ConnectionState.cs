namespace redb.Route.Core;

/// <summary>The state of one connection or link a <see cref="ConnectionSupervisor"/> watches.</summary>
public enum ConnectionState
{
    /// <summary>Connected, or not connected yet: the first connect is the start's business, not the supervisor's.</summary>
    Connected,

    /// <summary>
    /// Lost, and no attempt has failed yet (or the loss is younger than <see cref="Configuration.ReconnectOptions.WarningPeriod"/>).
    /// The endpoint's health is Warning.
    /// </summary>
    Recovering,

    /// <summary>Lost, and an attempt failed (or the warning period passed). The endpoint's health is Critical.</summary>
    Disconnected,
}
