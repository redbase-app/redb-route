using Azure.Messaging.ServiceBus;
using redb.Route.Abstractions;
using redb.Route.Batching;
using redb.Route.Core;

namespace redb.Route.AzureServiceBus;

/// <summary>
/// Endpoint options for Azure Service Bus. Bound from URI query parameters.
/// </summary>
public sealed class AzureServiceBusEndpointOptions : EndpointOptions
{
    // ── Connection ──

    /// <summary>Azure Service Bus connection string.</summary>
    [Sensitive]
    public string ConnectionString { get; set; } = "";

    /// <summary>Named connection factory from route context registry.</summary>
    [RegistryReference(typeof(AzureServiceBusConnectionFactory))]
    public string? ConnectionFactory { get; set; }

    /// <summary>
    /// A registry reference (<c>#name</c>) to an <see cref="redb.Route.Abstractions.IHeaderFilterStrategy"/> that
    /// decides which headers this endpoint carries between the exchange and a message's application properties, in
    /// place of <see cref="AzureServiceBusHeaderFilterStrategy"/>.
    /// </summary>
    [RegistryReference(typeof(IHeaderFilterStrategy))]
    public string? HeaderFilterStrategy { get; set; }

    // ── Entity ──

    /// <summary>Explicit queue name (overrides URI path).</summary>
    public string? QueueName { get; set; }

    /// <summary>Explicit topic name (overrides URI path).</summary>
    public string? TopicName { get; set; }

    /// <summary>Topic subscription name. When set, the entity is treated as a topic.</summary>
    public string? SubscriptionName { get; set; }

    // ── Consumer: Receive mode ──

    /// <summary>
    /// When a message is settled (<see cref="Core.AckMode"/>). <c>Manual</c> (default): received with PeekLock and
    /// completed after a turn that ended well, abandoned on failure (at-least-once). <c>Auto</c>: received with
    /// ReceiveAndDelete, the broker removes it on hand-off (at-most-once).
    /// </summary>
    public AckMode AckMode { get; set; } = AckMode.Manual;

    /// <inheritdoc />
    protected override string? UnknownParameterHint(string name)
        => name.Equals("enableBatch", StringComparison.OrdinalIgnoreCase) || name.Equals("batchMaxMessages", StringComparison.OrdinalIgnoreCase)
            ? $"'{name}' is gone: any list body is sent as one Service Bus batch, one message per element (a list of IMessage "
              + "with each element's own body and properties), as in Apache Camel; batchMaxSizeBytes bounds it."
            : name.Equals("receiveMode", StringComparison.OrdinalIgnoreCase)
            ? "'receiveMode' is replaced by 'ackMode': ackMode=manual (the default) is PeekLock, ackMode=auto is ReceiveAndDelete."
            : null;

    /// <summary>Maximum concurrent handler invocations: a number or "auto" (= max(CPU, 2)). Default 1.</summary>
    // A string so "auto" binds verbatim instead of silently degrading to the int default (В-7).
    public string? MaxConcurrentCalls { get; set; }

    /// <summary>Resolved handler parallelism (see <see cref="ConcurrencyOption"/>).</summary>
    public int ResolvedMaxConcurrentCalls => ConcurrencyOption.Resolve(MaxConcurrentCalls, "maxConcurrentCalls");

    /// <summary>Number of messages to pre-fetch into local buffer (default 0).</summary>
    public int PrefetchCount { get; set; }

    /// <summary>Maximum auto lock renewal duration in seconds (default 300 = 5 min).</summary>
    public int MaxAutoLockRenewalDuration { get; set; } = 300;

    /// <summary>Sub-queue to consume from: "deadletter" or "transferdeadletter".</summary>
    public string? SubQueue { get; set; }

    // ── Consumer: Sessions ──

    /// <summary>Enable session-aware consumer (default false).</summary>
    public bool EnableSessions { get; set; }

    /// <summary>Fixed session ID filter. Null = accept any session.</summary>
    public string? SessionId { get; set; }

    /// <summary>Maximum concurrent session handlers (default 1).</summary>
    public int MaxConcurrentSessions { get; set; } = 1;

    /// <summary>Session idle timeout in seconds. 0 = SDK default.</summary>
    public int SessionIdleTimeout { get; set; }

    // ── Consumer: Error handling ──

    /// <summary>Automatically dead-letter messages on processing error (default false).</summary>
    public bool AutoDeadLetter { get; set; }

    /// <summary>Dead-letter reason string when AutoDeadLetter is enabled.</summary>
    public string? DeadLetterReason { get; set; }

    // ── Consumer: Batch mode ──

    /// <summary>
    /// Batch mode (Apache Camel <c>batching</c>, the batch contract of every broker of redb.Route): the route gets one
    /// InOnly exchange whose body is a <c>List&lt;IMessage&gt;</c> of up to <see cref="MaxBatchMessages"/> messages,
    /// received with <c>ReceiveMessagesAsync</c> and settled once after the route: completed on success; on failure each
    /// is abandoned, or dead-lettered with <see cref="AutoDeadLetter"/>, as a failed single message is.
    /// </summary>
    public bool Batching { get; set; }

    /// <summary>Largest number of messages in a batch (default 100).</summary>
    public int? MaxBatchMessages { get; set; }

    /// <summary>
    /// Batch mode: a batch with messages is sent on once no message came for this many milliseconds, restarted by every
    /// message (default 1000).
    /// </summary>
    public int PollTimeoutMs { get; set; } = 1000;

    /// <summary>Batch mode: a batch is sent on once this many milliseconds have passed since its first message.</summary>
    public int? BatchingIntervalMs { get; set; }

    /// <summary>The batch options, or <c>null</c> outside batch mode. Set by <see cref="ResolveBatch"/>.</summary>
    internal BatchOptions? Batch { get; private set; }

    /// <summary>The default of <see cref="MaxBatchMessages"/>.</summary>
    internal const int DefaultMaxBatchMessages = 100;

    /// <summary>
    /// Resolves the batch options. Fails, naming the endpoint, where batch mode cannot work: a batch option without
    /// <c>batching=true</c>, a value out of range, and a session entity (<see cref="EnableSessions"/>): its messages are
    /// received and settled per session, and the batch consumer reads the entity's plain receiver.
    /// </summary>
    internal void ResolveBatch(string endpoint)
    {
        Batch = BatchOptions.Resolve(endpoint, Batching, MaxBatchMessages, PollTimeoutMs, BatchingIntervalMs, DefaultMaxBatchMessages);
        if (Batch is not null && EnableSessions)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': batching=true cannot be combined with enableSessions=true: the messages of a session " +
                "entity are received and settled per session. Consume the session entity message by message.");
    }

    // ── Producer: Transacted ──

    /// <summary>
    /// Producer: whether the send joins the enclosing <c>.Transacted()</c> block. Unset, it follows the block: deferred
    /// until the database commits inside one, sent at once outside. <c>true</c> requires a block and fails outside one;
    /// <c>false</c> sends at once even inside one, outside the block's transaction. A consumer always settles the
    /// delivery itself once the route has finished, so the option does not apply to it.
    /// </summary>
    public bool? Transacted { get; set; }

    /// <summary>
    /// Producer: the sends it defers in a <c>.Transacted()</c> block leave as one Service Bus batch when the block
    /// commits — Service Bus takes a batch to one entity whole or not at all — so they arrive together or not at all.
    /// The block's messages must fit in one batch (<see cref="BatchMaxSizeBytes"/>, and the entity's own limit); a block
    /// whose messages do not fit fails its commit and sends nothing. On a partitioned or session entity the messages of
    /// one batch must share the partition key or session id. Unset, the deferred sends go out one after the other.
    /// </summary>
    public bool BatchCommit { get; set; }

    // ── Producer: Send ──

    /// <summary>Dynamic message ID expression (supports ${...}).</summary>
    public DynamicValue<string>? MessageId { get; set; }

    /// <summary>Dynamic session ID for producer (supports ${...}).</summary>
    public DynamicValue<string>? ProducerSessionId { get; set; }

    /// <summary>Partition key for batching.</summary>
    public string? PartitionKey { get; set; }

    /// <summary>Delayed delivery in seconds (default 0 = immediate).</summary>
    public int ScheduleDelaySeconds { get; set; }

    /// <summary>Message TTL as TimeSpan string (e.g. "00:05:00").</summary>
    public string? TimeToLive { get; set; }

    // ── Producer: a list body ──

    /// <summary>
    /// Maximum size in bytes of the one Service Bus batch a list body or a <see cref="BatchCommit"/> block is sent as
    /// (default 256 KB). Messages that do not fit fail the send: nothing is dropped silently.
    /// </summary>
    public long BatchMaxSizeBytes { get; set; } = 256 * 1024;

    // ── Client retry settings ──

    /// <summary>Maximum retry count (default 3).</summary>
    public int RetryMaxRetries { get; set; } = 3;

    /// <summary>Initial retry delay in milliseconds (default 800).</summary>
    public int RetryDelayMs { get; set; } = 800;

    /// <summary>Maximum retry delay in milliseconds (default 60000).</summary>
    public int RetryMaxDelayMs { get; set; } = 60_000;

    /// <summary>Retry mode: Exponential (default) or Fixed.</summary>
    public string RetryMode { get; set; } = "Exponential";

    // ── Validation ──

    /// <inheritdoc />
    public override void Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString) && string.IsNullOrWhiteSpace(ConnectionFactory))
            throw new ArgumentOutOfRangeException(nameof(ConnectionString),
                "ConnectionString or ConnectionFactory is required");

        _ = ConcurrencyOption.Resolve(MaxConcurrentCalls, "maxConcurrentCalls"); // loud on garbage

        if (PrefetchCount < 0)
            throw new ArgumentOutOfRangeException(nameof(PrefetchCount), "Must be >= 0");

        if (MaxAutoLockRenewalDuration < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxAutoLockRenewalDuration), "Must be >= 0");

        if (MaxConcurrentSessions < 1)
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrentSessions), "Must be >= 1");

        if (!string.IsNullOrWhiteSpace(SubQueue)
            && !SubQueue.Equals("deadletter", StringComparison.OrdinalIgnoreCase)
            && !SubQueue.Equals("transferdeadletter", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentOutOfRangeException(nameof(SubQueue), "Must be deadletter or transferdeadletter");

        if (BatchMaxSizeBytes < 1)
            throw new ArgumentOutOfRangeException(nameof(BatchMaxSizeBytes), "Must be >= 1");

        if (BatchCommit && Transacted == false)
            throw new ArgumentException(
                "'batchCommit' sends the messages deferred in a .Transacted() block as one batch, and 'transacted=false' " +
                "sends at once, deferring none. Drop one of the two.");

        if (!RetryMode.Equals("Exponential", StringComparison.OrdinalIgnoreCase)
            && !RetryMode.Equals("Fixed", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentOutOfRangeException(nameof(RetryMode), "Must be Exponential or Fixed");
    }

    // ── Internal helpers ──

    /// <summary>Parsed receive mode enum.</summary>
    internal ServiceBusReceiveMode ParsedReceiveMode
        => AckMode == AckMode.Auto
            ? ServiceBusReceiveMode.ReceiveAndDelete
            : ServiceBusReceiveMode.PeekLock;

    /// <summary>Parsed sub-queue enum.</summary>
    internal Azure.Messaging.ServiceBus.SubQueue? ParsedSubQueue
        => SubQueue?.ToLowerInvariant() switch
        {
            "deadletter" => Azure.Messaging.ServiceBus.SubQueue.DeadLetter,
            "transferdeadletter" => Azure.Messaging.ServiceBus.SubQueue.TransferDeadLetter,
            _ => null
        };

    /// <summary>Parsed retry mode enum.</summary>
    internal ServiceBusRetryMode ParsedRetryMode
        => RetryMode.Equals("Fixed", StringComparison.OrdinalIgnoreCase)
            ? ServiceBusRetryMode.Fixed
            : ServiceBusRetryMode.Exponential;
}
