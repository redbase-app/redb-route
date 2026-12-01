namespace redb.Route.Batching;

/// <summary>
/// Receives up to <paramref name="max"/> messages into <paramref name="into"/>, waiting at most
/// <paramref name="wait"/> for the first of them, and returns how many it added. A transport that hands out one
/// message at a time adds at most one; one that receives several in a call (SQS) adds up to <paramref name="max"/>.
/// It never adds more than <paramref name="max"/>.
/// </summary>
public delegate ValueTask<int> BatchReceive<TItem>(List<TItem> into, int max, TimeSpan wait, CancellationToken ct);

/// <summary>A batch the collector gathered.</summary>
/// <param name="Items">The messages, in the order they were received.</param>
/// <param name="Interrupted">
/// The consumer stopped while the batch was still being collected. Such a batch is not run: the consumer gives its
/// messages back to the broker (<see cref="IBatchSettlement{TItem}.ReturnAsync"/>).
/// </param>
public readonly record struct CollectedBatch<TItem>(IReadOnlyList<TItem> Items, bool Interrupted);

/// <summary>
/// Collects a batch by the contract of <see cref="BatchOptions"/>: the first message is awaited for
/// <see cref="BatchOptions.PollTimeout"/>; after it the batch grows until it holds
/// <see cref="BatchOptions.MaxMessages"/>, until no message came for <see cref="BatchOptions.PollTimeout"/>, or until
/// <see cref="BatchOptions.Interval"/> has passed since its first message. One implementation for every broker: the
/// transport supplies only <see cref="BatchReceive{TItem}"/>.
/// </summary>
public sealed class BatchCollector<TItem>
{
    private readonly BatchOptions _options;
    private readonly BatchReceive<TItem> _receive;
    private readonly TimeProvider _time;

    /// <summary>Creates a collector over a transport's receive.</summary>
    public BatchCollector(BatchOptions options, BatchReceive<TItem> receive, TimeProvider? time = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _receive = receive ?? throw new ArgumentNullException(nameof(receive));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Collects one batch. Returns an empty batch when no message came within <see cref="BatchOptions.PollTimeout"/>,
    /// so the caller's loop gets to look at its stop token; returns the messages received so far, marked
    /// <see cref="CollectedBatch{TItem}.Interrupted"/>, when <paramref name="stop"/> fires mid-batch.
    /// </summary>
    public async Task<CollectedBatch<TItem>> CollectAsync(CancellationToken stop)
    {
        var items = new List<TItem>(Math.Min(_options.MaxMessages, 1024));
        if (stop.IsCancellationRequested)
            return new(items, Interrupted: false);

        try
        {
            await _receive(items, _options.MaxMessages, _options.PollTimeout, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return new(items, Interrupted: items.Count > 0);
        }
        if (items.Count == 0)
            return new(items, Interrupted: false);

        var now = _time.GetUtcNow();
        var hardDeadline = _options.Interval is { } interval ? now + interval : DateTimeOffset.MaxValue;
        var idleDeadline = now + _options.PollTimeout;

        while (items.Count < _options.MaxMessages)
        {
            if (stop.IsCancellationRequested)
                return new(items, Interrupted: true);

            now = _time.GetUtcNow();
            var deadline = idleDeadline < hardDeadline ? idleDeadline : hardDeadline;
            var wait = deadline - now;
            if (wait <= TimeSpan.Zero)
                break;

            int added;
            try
            {
                added = await _receive(items, _options.MaxMessages - items.Count, wait, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return new(items, Interrupted: true);
            }

            if (added > 0)
                idleDeadline = _time.GetUtcNow() + _options.PollTimeout;
        }

        return new(items, Interrupted: false);
    }
}
