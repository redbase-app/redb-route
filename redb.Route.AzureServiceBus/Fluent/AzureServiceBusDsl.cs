using redb.Route.Core;

namespace redb.Route.AzureServiceBus.Fluent;

/// <summary>
/// Fluent DSL entry point for Azure Service Bus URIs.
/// <example>
/// <code>
/// .From(Asb.Queue("orders").ConnectionString("Endpoint=sb://...").Build())
/// .To(Asb.Topic("events", "my-sub").ConnectionString("...").Build())
/// </code>
/// </example>
/// </summary>
public static class Asb
{
    /// <summary>Creates a builder targeting a queue.</summary>
    public static AzureServiceBusBuilder Queue(string queueName)
        => new(queueName, isTopic: false);

    /// <summary>Creates a builder targeting a topic with a subscription.</summary>
    public static AzureServiceBusBuilder Topic(string topicName, string subscriptionName)
        => new AzureServiceBusBuilder(topicName, isTopic: true)
            .SubscriptionName(subscriptionName);
}

/// <summary>
/// Fluent builder for constructing <c>asb://</c> endpoint URIs.
/// </summary>
public sealed class AzureServiceBusBuilder
{
    private readonly string _entity;
    private readonly bool _isTopic;
    private readonly Dictionary<string, string> _params = new(StringComparer.OrdinalIgnoreCase);

    internal AzureServiceBusBuilder(string entity, bool isTopic)
    {
        _entity = entity;
        _isTopic = isTopic;
    }

    // ── Connection ──

    /// <summary>Sets the connection string.</summary>
    public AzureServiceBusBuilder ConnectionString(string cs) => Set("connectionString", cs);

    /// <summary>Sets the named connection factory from registry.</summary>
    public AzureServiceBusBuilder ConnectionFactory(string name) => Set("connectionFactory", name);

    // ── Entity ──

    /// <summary>Sets the topic subscription name.</summary>
    public AzureServiceBusBuilder SubscriptionName(string name) => Set("subscriptionName", name);

    /// <summary>Sets the sub-queue: "deadletter" or "transferdeadletter".</summary>
    public AzureServiceBusBuilder SubQueue(string sq) => Set("subQueue", sq);

    // ── Consumer ──

    /// <summary>When a message is settled: after the route with PeekLock (<see cref="Core.AckMode.Manual"/>, default) or on hand-off with ReceiveAndDelete (<see cref="Core.AckMode.Auto"/>).</summary>
    public AzureServiceBusBuilder AckMode(AckMode mode) => Set("ackMode", mode.ToString().ToLowerInvariant());

    /// <summary>Sets maximum concurrent message handler calls.</summary>
    public AzureServiceBusBuilder MaxConcurrentCalls(int n) => Set("maxConcurrentCalls", n);

    /// <summary>Handler parallelism as a string: a number or "auto" (= max(CPU, 2)).</summary>
    public AzureServiceBusBuilder MaxConcurrentCalls(string n) => Set("maxConcurrentCalls", n);

    /// <summary>Batch mode (<c>batching=true</c>): the route gets the messages as a <c>List&lt;IMessage&gt;</c>.</summary>
    public AzureServiceBusBuilder Batching(bool v = true) => Set("batching", v);

    /// <summary>Largest number of messages in a batch (<c>maxBatchMessages</c>, default 100).</summary>
    public AzureServiceBusBuilder MaxBatchMessages(int n) => Set("maxBatchMessages", n);

    /// <summary>Batch mode: the idle timeout in milliseconds, restarted by every message (<c>pollTimeoutMs</c>, default 1000).</summary>
    public AzureServiceBusBuilder PollTimeoutMs(int ms) => Set("pollTimeoutMs", ms);

    /// <summary>Batch mode: the hard limit in milliseconds since a batch's first message (<c>batchingIntervalMs</c>).</summary>
    public AzureServiceBusBuilder BatchingIntervalMs(int ms) => Set("batchingIntervalMs", ms);

    /// <summary>Sets message pre-fetch count.</summary>
    public AzureServiceBusBuilder PrefetchCount(int n) => Set("prefetchCount", n);

    /// <summary>Sets maximum auto lock renewal duration in seconds.</summary>
    public AzureServiceBusBuilder MaxAutoLockRenewalDuration(int sec) => Set("maxAutoLockRenewalDuration", sec);

    /// <summary>
    /// Sets <c>transacted</c> for a producer: <c>true</c> requires an enclosing <c>.Transacted()</c> block,
    /// <c>false</c> sends at once even inside one; left unset, the producer follows the block.
    /// </summary>
    public AzureServiceBusBuilder Transacted(bool v = true) => Set("transacted", v);

    /// <summary>
    /// Sets <c>batchCommit</c>: the sends this producer defers in a <c>.Transacted()</c> block leave as one Service Bus
    /// batch, all or none; the block's messages must fit in one batch.
    /// </summary>
    public AzureServiceBusBuilder BatchCommit(bool v = true) => Set("batchCommit", v);

    /// <summary>Enables automatic dead-lettering on processing error.</summary>
    public AzureServiceBusBuilder AutoDeadLetter(bool v = true) => Set("autoDeadLetter", v);

    /// <summary>Sets dead-letter reason string.</summary>
    public AzureServiceBusBuilder DeadLetterReason(string reason) => Set("deadLetterReason", reason);

    // ── Sessions ──

    /// <summary>Enables session-aware consumer.</summary>
    public AzureServiceBusBuilder EnableSessions(bool v = true) => Set("enableSessions", v);

    /// <summary>Sets fixed session ID filter.</summary>
    public AzureServiceBusBuilder SessionId(string id) => Set("sessionId", id);

    /// <summary>Sets maximum concurrent session handlers.</summary>
    public AzureServiceBusBuilder MaxConcurrentSessions(int n) => Set("maxConcurrentSessions", n);

    /// <summary>Sets session idle timeout in seconds.</summary>
    public AzureServiceBusBuilder SessionIdleTimeout(int sec) => Set("sessionIdleTimeout", sec);

    // ── Producer ──

    /// <summary>Sets dynamic message ID expression.</summary>
    public AzureServiceBusBuilder MessageId(string expr) => Set("messageId", expr);

    /// <summary>Sets dynamic session ID for producer.</summary>
    public AzureServiceBusBuilder ProducerSessionId(string expr) => Set("producerSessionId", expr);

    /// <summary>Sets partition key.</summary>
    public AzureServiceBusBuilder PartitionKey(string key) => Set("partitionKey", key);

    /// <summary>Sets delayed delivery in seconds.</summary>
    public AzureServiceBusBuilder ScheduleDelaySeconds(int sec) => Set("scheduleDelaySeconds", sec);

    /// <summary>Sets message TTL as TimeSpan string (e.g. "00:05:00").</summary>
    public AzureServiceBusBuilder TimeToLive(string ttl) => Set("timeToLive", ttl);

    /// <summary>Sets maximum batch size in bytes.</summary>
    public AzureServiceBusBuilder BatchMaxSizeBytes(long bytes) => Set("batchMaxSizeBytes", bytes);

    // ── Retry ──

    /// <summary>Sets maximum retry count.</summary>
    public AzureServiceBusBuilder RetryMaxRetries(int n) => Set("retryMaxRetries", n);

    /// <summary>Sets retry mode: "Exponential" or "Fixed".</summary>
    public AzureServiceBusBuilder RetryMode(string mode) => Set("retryMode", mode);

    // ── Build ──

    /// <summary>Builds the <c>asb://</c> endpoint URI string.</summary>
    public string Build()
    {
        var qs = string.Join("&", _params.Select(kv =>
            $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        return qs.Length > 0
            ? $"asb://{_entity}?{qs}"
            : $"asb://{_entity}";
    }

    /// <inheritdoc />
    public override string ToString() => Build();

    /// <summary>Implicit conversion to string (calls <see cref="Build"/>).</summary>
    public static implicit operator string(AzureServiceBusBuilder builder) => builder.Build();

    private AzureServiceBusBuilder Set(string key, object value)
    {
        _params[key] = value.ToString()!;
        return this;
    }
}
