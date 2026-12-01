using redb.Route.Core;

namespace redb.Route.Sqs;

/// <summary>
/// Options for an SQS endpoint (<c>sqs://queue-name?...</c>). The queue name is taken from the URI
/// path; every value below is bound from the query string. Consumer and producer options coexist —
/// only the relevant subset applies to each direction.
/// </summary>
public sealed class SqsEndpointOptions : AwsEndpointOptions
{
    // ── Addressing ────────────────────────────────────────────────────
    /// <summary>Explicit queue URL. When empty it is resolved from the queue name (path) at start.</summary>
    public string QueueUrl { get; set; } = "";

    /// <summary>Create the queue if it does not exist (uses the queue name; FIFO if it ends in <c>.fifo</c>). Default false.</summary>
    public bool AutoCreateQueue { get; set; }

    // ── Consumer (receive) ────────────────────────────────────────────
    /// <summary>Long-poll wait time in seconds (0–20). Default 20 — fewer empty receives, lower cost.</summary>
    public int WaitTimeSeconds { get; set; } = 20;

    /// <summary>Messages fetched per <c>ReceiveMessage</c> call (1–10). Default 10.</summary>
    public int MaxNumberOfMessages { get; set; } = 10;

    /// <summary>Visibility timeout in seconds for received messages. 0 = use the queue default.</summary>
    public int VisibilityTimeout { get; set; }

    /// <summary>Concurrent receive/processing loops: a number or "auto" (= max(CPU, 2)). Default 1 (serial).</summary>
    // A string so "auto" binds verbatim instead of silently degrading to the int default (В-7).
    public string? ConcurrentConsumers { get; set; }

    /// <summary>Resolved consumer parallelism (see <see cref="ConcurrencyOption"/>).</summary>
    public int ResolvedConcurrentConsumers => ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers");

    /// <summary>
    /// Keep extending a message's visibility while it is still being processed, so long handlers never
    /// trigger redelivery. Requires <see cref="VisibilityTimeout"/> &gt; 0. Default false.
    /// </summary>
    public bool ExtendMessageVisibility { get; set; }

    /// <summary>
    /// When a message is deleted from the queue (<see cref="Core.AckMode"/>). <c>Manual</c> (default): after a turn that
    /// ended well; a failed one becomes visible again (at-least-once). <c>Auto</c>: on receipt, before the route runs
    /// (at-most-once).
    /// </summary>
    public AckMode AckMode { get; set; } = AckMode.Manual;

    /// <inheritdoc />
    protected override string? UnknownParameterHint(string name)
        => name.Equals("deleteAfterRead", StringComparison.OrdinalIgnoreCase)
            ? "'deleteAfterRead' is replaced by 'ackMode': ackMode=manual (the default) deletes after the route, as " +
              "deleteAfterRead=true did; ackMode=auto deletes on receipt. deleteAfterRead=false never deleted a message, " +
              "so every message came back after its visibility timeout."
            : null;

    /// <summary>
    /// On processing failure, immediately reset visibility to 0 so the message is redelivered at once
    /// (rather than waiting out the visibility timeout). Default false.
    /// </summary>
    public bool ResetVisibilityOnFailure { get; set; }

    /// <summary>Comma-separated system attribute names to request (e.g. <c>All</c>). Default <c>All</c>.</summary>
    public string AttributeNames { get; set; } = "All";

    /// <summary>Comma-separated message-attribute names to request. Default <c>All</c>.</summary>
    public string MessageAttributeNames { get; set; } = "All";

    // ── Batch mode ──

    /// <summary>
    /// Batch mode (Apache Camel <c>batching</c>): the route gets one InOnly exchange whose body is a
    /// <c>List&lt;IMessage&gt;</c> of up to <see cref="MaxBatchMessages"/> messages, deleted once after the route.
    /// Collection is ruled by the batch options: <see cref="MaxNumberOfMessages"/>, <see cref="WaitTimeSeconds"/> and
    /// <see cref="Delay"/> are not used in batch mode. A batch's messages stay invisible while it is collected and
    /// routed, so <see cref="VisibilityTimeout"/> (or the queue's own) must cover both.
    /// </summary>
    public bool Batching { get; set; }

    /// <summary>Largest number of messages in a batch (default 10). Collected over several receives of up to 10.</summary>
    public int? MaxBatchMessages { get; set; }

    /// <summary>
    /// Batch mode: a batch with messages is sent on once no message came for this many milliseconds, restarted by every
    /// receive that brought one (default 1000). A receive waits at least a second (SQS long-poll is in seconds).
    /// </summary>
    public int PollTimeoutMs { get; set; } = 1000;

    /// <summary>Batch mode: a batch is sent on once this many milliseconds have passed since its first message.</summary>
    public int? BatchingIntervalMs { get; set; }

    /// <summary>The default of <see cref="MaxBatchMessages"/>: one receive's worth.</summary>
    internal const int DefaultMaxBatchMessages = 10;

    /// <summary>The batch options, or <c>null</c> outside batch mode. Set by <see cref="ResolveBatch"/>.</summary>
    internal redb.Route.Batching.BatchOptions? Batch { get; private set; }

    /// <summary>
    /// Resolves the batch options. Fails, naming the endpoint, for a batch option without <c>batching=true</c>, a value
    /// out of range, and <c>extendMessageVisibility</c> (a batch is not kept invisible message by message: set a
    /// <c>visibilityTimeout</c> longer than a batch's route).
    /// </summary>
    internal void ResolveBatch(string endpoint)
    {
        Batch = redb.Route.Batching.BatchOptions.Resolve(endpoint, Batching, MaxBatchMessages, PollTimeoutMs,
            BatchingIntervalMs, DefaultMaxBatchMessages);
        if (Batch is not null && ExtendMessageVisibility)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': batching=true cannot be combined with extendMessageVisibility: give the queue a " +
                "visibilityTimeout longer than a batch's route instead.");
    }

    /// <summary>
    /// Producer: whether the send joins the enclosing <c>.Transacted()</c> block. Unset, it follows the block: deferred
    /// until the database commits inside one, sent at once outside. <c>true</c> requires a block and fails outside one;
    /// <c>false</c> sends at once even inside one. A consumer always deletes the message itself once the route has
    /// finished successfully, so the option does not apply to it.
    /// </summary>
    public bool? Transacted { get; set; }

    /// <summary>Delay in milliseconds after an empty receive before polling again. Default 0.</summary>
    public int Delay { get; set; }

    /// <summary>Initial delay in milliseconds before the first poll. Default 0.</summary>
    public int InitialDelay { get; set; }

    // ── Producer (send) ───────────────────────────────────────────────
    /// <summary>Delivery delay in seconds for sent messages (0–900). Default 0.</summary>
    public int DelaySeconds { get; set; }

    /// <summary>FIFO message group id (required for FIFO queues). Supports <c>${...}</c> expressions.</summary>
    public DynamicValue<string>? MessageGroupId { get; set; }

    /// <summary>FIFO deduplication id. Supports <c>${...}</c> expressions. Omit when the queue has content-based dedup.</summary>
    public DynamicValue<string>? MessageDeduplicationId { get; set; }

    /// <inheritdoc />
    public override void Validate()
    {
        ValidateAws();

        if (WaitTimeSeconds is < 0 or > 20)
            throw new ArgumentException($"waitTimeSeconds must be 0–20. Got: {WaitTimeSeconds}");
        if (MaxNumberOfMessages is < 1 or > 10)
            throw new ArgumentException($"maxNumberOfMessages must be 1–10. Got: {MaxNumberOfMessages}");
        _ = ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers"); // loud on garbage
        if (VisibilityTimeout < 0)
            throw new ArgumentException($"visibilityTimeout cannot be negative. Got: {VisibilityTimeout}");
        if (ExtendMessageVisibility && VisibilityTimeout <= 0)
            throw new ArgumentException("extendMessageVisibility requires visibilityTimeout > 0.");
        if (AckMode == AckMode.Auto && (ExtendMessageVisibility || ResetVisibilityOnFailure))
            throw new ArgumentException(
                "ackMode=auto deletes a message on receipt, so there is no visibility left to extend or reset: " +
                "extendMessageVisibility and resetVisibilityOnFailure need ackMode=manual.");
        if (DelaySeconds is < 0 or > 900)
            throw new ArgumentException($"delaySeconds must be 0–900. Got: {DelaySeconds}");
    }
}
