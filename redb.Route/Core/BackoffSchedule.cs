namespace redb.Route.Core;

/// <summary>
/// A pause that grows after each failed attempt: <see cref="First"/>, then multiplied by <see cref="Multiplier"/> each
/// time, never longer than <see cref="Max"/>. Shared by the start retry of a consumer
/// (<see cref="Configuration.ConsumerStartRetryOptions"/>) and the reconnect of a lost connection
/// (<see cref="ConnectionSupervisor"/>), so both count their pauses the same way.
/// </summary>
internal readonly record struct BackoffSchedule(TimeSpan First, double Multiplier, TimeSpan Max)
{
    /// <summary>The pause after <paramref name="current"/> has passed and the attempt after it failed too.</summary>
    public TimeSpan Next(TimeSpan current) =>
        TimeSpan.FromTicks((long)Math.Min(current.Ticks * Multiplier, Max.Ticks));

    /// <summary>
    /// Checks the three values of a schedule configured under <paramref name="section"/>; the messages name the
    /// configuration key (<c>ConsumerStartRetry.Delay</c>, <c>Reconnect.MaxDelay</c>).
    /// </summary>
    public static void Validate(string section, TimeSpan first, double multiplier, TimeSpan max)
    {
        if (first <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException("Delay", first, $"{section}.Delay must be positive.");
        if (max < first)
            throw new ArgumentOutOfRangeException("MaxDelay", max, $"{section}.MaxDelay must not be shorter than Delay.");
        if (max.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException("MaxDelay", max, $"{section}.MaxDelay must not exceed 24 days.");
        if (double.IsNaN(multiplier) || multiplier < 1.0)
            throw new ArgumentOutOfRangeException("Multiplier", multiplier, $"{section}.Multiplier must be 1 or more.");
    }
}
