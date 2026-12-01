namespace redb.Route.Configuration;

/// <summary>
/// Retry of a consumer that failed to start with its context (<c>RedbRoute:ConsumerStartRetry</c>), the back-off of
/// Apache Camel's supervising route controller. A broker or a server that is not up yet when the context starts
/// leaves the route <c>Errored</c>; the context then starts its consumer again in the background, with a pause that
/// grows from <see cref="Delay"/> by <see cref="Multiplier"/> up to <see cref="MaxDelay"/>, until it starts or
/// <see cref="MaxAttempts"/> runs out. The route stays <c>Errored</c> while it waits, so health reports it.
/// </summary>
public sealed class ConsumerStartRetryOptions
{
    /// <summary>Whether a consumer that failed to start is started again. Default: <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Pause before the first retry (Camel <c>backOffDelay</c>). Default: 2 seconds.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Factor the pause grows by after each failed retry (Camel <c>backOffMultiplier</c>). Default: 2.</summary>
    public double Multiplier { get; set; } = 2.0;

    /// <summary>The longest pause between two retries (Camel <c>backOffMaxDelay</c>). Default: 1 minute.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How many retries a consumer gets; <c>0</c> retries until the context stops (Camel <c>backOffMaxAttempts</c>).
    /// After the last one the route stays <c>Errored</c>. Default: <c>0</c>.
    /// </summary>
    public int MaxAttempts { get; set; }

    /// <summary>
    /// Whether an <c>Errored</c> route whose consumer waits for a start retry makes health Unhealthy (Camel
    /// <c>unhealthyOnRestarting</c>); <c>false</c> reports it Degraded. Default: <c>true</c>, as in Camel since 4.7.
    /// </summary>
    public bool UnhealthyOnRestarting { get; set; } = true;

    /// <summary>
    /// Whether an <c>Errored</c> route no start retry waits for (the retries ran out, retry is off, or a route policy
    /// refused the start) makes health Unhealthy (Camel <c>unhealthyOnExhausted</c>); <c>false</c> reports it Degraded.
    /// Default: <c>true</c>, as in Camel since 4.7.
    /// </summary>
    public bool UnhealthyOnExhausted { get; set; } = true;

    /// <summary>
    /// Whether an <c>Errored</c> route makes health Unhealthy rather than Degraded: <see cref="UnhealthyOnRestarting"/>
    /// while a start retry waits for it (<paramref name="retryPending"/>), <see cref="UnhealthyOnExhausted"/> otherwise.
    /// </summary>
    public bool ErroredRouteIsUnhealthy(bool retryPending) => retryPending ? UnhealthyOnRestarting : UnhealthyOnExhausted;

    internal void Validate()
    {
        if (Delay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(Delay), Delay, "ConsumerStartRetry.Delay must be positive.");
        if (MaxDelay < Delay)
            throw new ArgumentOutOfRangeException(nameof(MaxDelay), MaxDelay,
                "ConsumerStartRetry.MaxDelay must not be shorter than Delay.");
        if (MaxDelay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(MaxDelay), MaxDelay,
                "ConsumerStartRetry.MaxDelay must not exceed 24 days.");
        if (double.IsNaN(Multiplier) || Multiplier < 1.0)
            throw new ArgumentOutOfRangeException(nameof(Multiplier), Multiplier,
                "ConsumerStartRetry.Multiplier must be 1 or more.");
        if (MaxAttempts < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxAttempts), MaxAttempts,
                "ConsumerStartRetry.MaxAttempts must be 0 (no limit) or more.");
    }
}
