namespace redb.Route.Configuration;

/// <summary>
/// Reconnect after a connection or a link is lost while a route runs (<c>RedbRoute:Reconnect</c>). The start of a
/// consumer has its own retry (<see cref="ConsumerStartRetryOptions"/>); this one keeps the route <c>Started</c> and
/// reports the loss through the endpoint's health. Used by every connector that reports its connections to a
/// <see cref="Core.ConnectionSupervisor"/>.
/// </summary>
public sealed class ReconnectOptions
{
    /// <summary>Pause before the first attempt after a loss. Default: 1 second.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Factor the pause grows by after each failed attempt. Default: 2.</summary>
    public double Multiplier { get; set; } = 2.0;

    /// <summary>The longest pause between two attempts. Default: 30 seconds.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest wait for one connect of an attempt. A connect that has not finished by then counts as failed, and a
    /// connection it still opens later is closed. Guards against clients whose connect can hang. Default: 30 seconds.
    /// </summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a loss is reported as health Warning before it turns Critical, for clients that heal short blips by
    /// themselves. Default: zero, so the first failed attempt makes the endpoint Critical (and the route Unhealthy when
    /// the endpoint is its source).
    /// </summary>
    public TimeSpan WarningPeriod { get; set; } = TimeSpan.Zero;

    /// <summary>The pauses between attempts: <see cref="Delay"/>, grown by <see cref="Multiplier"/> up to <see cref="MaxDelay"/>.</summary>
    internal Core.BackoffSchedule Schedule => new(Delay, Multiplier, MaxDelay);

    internal void Validate()
    {
        Core.BackoffSchedule.Validate("Reconnect", Delay, Multiplier, MaxDelay);
        if (AttemptTimeout <= TimeSpan.Zero || AttemptTimeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(AttemptTimeout), AttemptTimeout,
                "Reconnect.AttemptTimeout must be positive and not exceed 24 days.");
        if (WarningPeriod < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(WarningPeriod), WarningPeriod,
                "Reconnect.WarningPeriod must not be negative.");
    }
}
