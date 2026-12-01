namespace redb.Route.Batching;

/// <summary>
/// How a batch consumer collects a batch, one contract for every broker, with Apache Camel's names: a batch is sent on
/// once it holds <see cref="MaxMessages"/> messages, once no message came for <see cref="PollTimeout"/> (the idle
/// timeout, restarted by every message), or once <see cref="Interval"/> has passed since its first message (the hard
/// limit), whichever comes first.
/// </summary>
public sealed record BatchOptions
{
    /// <summary>Endpoint option that switches batch mode on; no other option does.</summary>
    public const string BatchingOption = "batching";

    /// <summary>Endpoint option for <see cref="MaxMessages"/>.</summary>
    public const string MaxBatchMessagesOption = "maxBatchMessages";

    /// <summary>Endpoint option for <see cref="PollTimeout"/>, in milliseconds.</summary>
    public const string PollTimeoutMsOption = "pollTimeoutMs";

    /// <summary>Endpoint option for <see cref="Interval"/>, in milliseconds.</summary>
    public const string BatchingIntervalMsOption = "batchingIntervalMs";

    /// <summary>Largest number of messages in one batch.</summary>
    public int MaxMessages { get; }

    /// <summary>A batch with messages is sent on when no further message came for this long.</summary>
    public TimeSpan PollTimeout { get; }

    /// <summary>A batch is sent on when this much time has passed since its first message; <c>null</c>: no limit.</summary>
    public TimeSpan? Interval { get; }

    /// <summary>Creates batch options; values out of range throw.</summary>
    public BatchOptions(int maxMessages, TimeSpan pollTimeout, TimeSpan? interval = null)
    {
        if (Problem(maxMessages, pollTimeout, interval) is { } problem)
            throw new ArgumentOutOfRangeException(null, problem);
        MaxMessages = maxMessages;
        PollTimeout = pollTimeout;
        Interval = interval;
    }

    /// <summary>
    /// The batch options of an endpoint from its option values, or <c>null</c> when batch mode is off. A batch option
    /// set without <c>batching=true</c> means nothing, so it fails the start, naming the endpoint, as does a value out of
    /// range.
    /// </summary>
    /// <param name="endpoint">The endpoint, for the message (sanitized by the caller).</param>
    /// <param name="batching">The <c>batching</c> option.</param>
    /// <param name="maxBatchMessages">The <c>maxBatchMessages</c> option, <c>null</c> when not set.</param>
    /// <param name="pollTimeoutMs">The <c>pollTimeoutMs</c> option of the connector, its default applied.</param>
    /// <param name="batchingIntervalMs">The <c>batchingIntervalMs</c> option, <c>null</c> when not set.</param>
    /// <param name="defaultMaxBatchMessages">The connector's default for <c>maxBatchMessages</c>.</param>
    public static BatchOptions? Resolve(string endpoint, bool batching, int? maxBatchMessages, int pollTimeoutMs,
        int? batchingIntervalMs, int defaultMaxBatchMessages)
    {
        if (!batching)
        {
            var stray = maxBatchMessages is not null ? MaxBatchMessagesOption
                : batchingIntervalMs is not null ? BatchingIntervalMsOption
                : null;
            if (stray is not null)
                throw new InvalidOperationException(
                    $"Endpoint '{endpoint}' sets {stray} without {BatchingOption}=true: a batch option without batch mode " +
                    $"means nothing. Add {BatchingOption}=true, or remove {stray}.");
            return null;
        }

        var max = maxBatchMessages ?? defaultMaxBatchMessages;
        var poll = TimeSpan.FromMilliseconds(pollTimeoutMs);
        TimeSpan? interval = batchingIntervalMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null;
        if (Problem(max, poll, interval) is { } problem)
            throw new InvalidOperationException($"Endpoint '{endpoint}': {problem}");
        return new BatchOptions(max, poll, interval);
    }

    private static string? Problem(int maxMessages, TimeSpan pollTimeout, TimeSpan? interval) =>
        maxMessages < 1 ? $"{MaxBatchMessagesOption} must be at least 1, not {maxMessages}."
        : pollTimeout <= TimeSpan.Zero ? $"{PollTimeoutMsOption} must be positive, not {pollTimeout.TotalMilliseconds}."
        : interval is { } i && i <= TimeSpan.Zero ? $"{BatchingIntervalMsOption} must be positive, not {i.TotalMilliseconds}."
        : null;
}
