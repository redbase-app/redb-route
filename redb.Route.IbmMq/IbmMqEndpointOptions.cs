using redb.Route.Abstractions;
using redb.Route.Batching;
using redb.Route.Core;

namespace redb.Route.IbmMq;

/// <summary>
/// Destination type for IBM MQ endpoints.
/// </summary>
public enum IbmMqDestinationType
{
    /// <summary>Point-to-point queue.</summary>
    Queue,

    /// <summary>Publish/subscribe topic.</summary>
    Topic
}

/// <summary>
/// Consumer receive strategy.
/// </summary>
public enum IbmMqReceiveMode
{
    /// <summary>
    /// Synchronous MQGET-WAIT poll loop (IBM.WMQ). Default, battle-tested, but the managed
    /// client carries an internal ~500&#160;ms poll tick, so delivery latency is ~250–500&#160;ms.
    /// </summary>
    Poll,

    /// <summary>
    /// Event-driven push via XMS .NET <c>MessageListener</c> (IBM.XMS). The broker pushes
    /// messages the instant they arrive, dropping delivery latency to &lt;50&#160;ms. This is the
    /// only supported event-driven receive path on the managed .NET client (IBM.WMQ exposes no
    /// public MQCB). Opt-in — <see cref="Poll"/> remains the default fallback.
    /// </summary>
    Listener
}

/// <summary>
/// IBM MQ message persistence mode.
/// </summary>
public enum IbmMqPersistence
{
    /// <summary>Use the queue's default persistence setting.</summary>
    AsQDef = -1,

    /// <summary>Non-persistent (faster, may be lost on restart).</summary>
    NonPersistent = 0,

    /// <summary>Persistent (written to disk, survives restart).</summary>
    Persistent = 1
}

/// <summary>
/// IBM MQ message type (MQMT_*).
/// </summary>
public enum IbmMqMessageType
{
    /// <summary>Normal one-way message.</summary>
    Datagram = 8,

    /// <summary>Request expecting a reply.</summary>
    Request = 1,

    /// <summary>Reply to a request.</summary>
    Reply = 2,

    /// <summary>Report message.</summary>
    Report = 4
}

/// <summary>
/// Target client mode — controls whether MQRFH2 headers are included.
/// </summary>
public enum IbmMqTargetClient
{
    /// <summary>Include MQRFH2 for JMS interoperability.</summary>
    Jms,

    /// <summary>Raw MQMD only — no RFH2 header.</summary>
    Mq
}

/// <summary>
/// RPC correlation pattern — how replies are matched to requests.
/// </summary>
public enum IbmMqCorrelationPattern
{
    /// <summary>Reply CorrelId = Request MsgId (standard IBM MQ pattern).</summary>
    MsgId,

    /// <summary>Reply CorrelId = Request CorrelId (JMS pattern).</summary>
    CorrelId
}

/// <summary>
/// Endpoint options for IBM MQ transport. All properties are auto-bound from URI query parameters.
/// <para>
/// URI format: <c>ibmmq:QUEUE.NAME?host=mq-host&amp;port=1414&amp;channel=DEV.APP.SVRCONN&amp;queueManager=QM1</c>
/// </para>
/// </summary>
public sealed class IbmMqEndpointOptions : EndpointOptions
{
    // ── Connection ───────────────────────────────────────────────────

    /// <summary>Named connection factory from registry. Takes priority over inline params.</summary>
    [RegistryReference(typeof(IbmMqConnectionFactory))]
    public string? ConnectionFactory { get; set; }

    /// <summary>
    /// A registry reference (<c>#name</c>) to an <see cref="redb.Route.Abstractions.IHeaderFilterStrategy"/> that
    /// decides which headers this endpoint carries between the exchange and the message's header catalogue (a
    /// request, a consumed message, a reply both ways), in place of <see cref="IbmMqHeaderFilterStrategy"/>.
    /// </summary>
    [RegistryReference(typeof(IHeaderFilterStrategy))]
    public string? HeaderFilterStrategy { get; set; }

    /// <summary>Queue manager hostname. (default: localhost)</summary>
    public string Host { get; set; } = "localhost";

    /// <summary>Queue manager listener port. (default: 1414)</summary>
    public int Port { get; set; } = 1414;

    /// <summary>Server-connection channel name. (default: DEV.APP.SVRCONN)</summary>
    public string Channel { get; set; } = "DEV.APP.SVRCONN";

    /// <summary>Queue manager name. (required)</summary>
    public string QueueManager { get; set; } = "QM1";

    /// <summary>Authentication user.</summary>
    public string? User { get; set; }

    /// <summary>Authentication password.</summary>
    [Sensitive]
    public string? Password { get; set; }

    /// <summary>Client identifier for connection tracking.</summary>
    public string? ClientId { get; set; }

    // ── Destination ──────────────────────────────────────────────────

    /// <summary>Destination type: Queue or Topic. (default: Queue)</summary>
    public IbmMqDestinationType DestinationType { get; set; } = IbmMqDestinationType.Queue;

    // ── Consumer ─────────────────────────────────────────────────────

    /// <summary>
    /// Receive strategy: <c>Poll</c> (synchronous MQGET-WAIT, default) or <c>Listener</c>
    /// (event-driven XMS <c>MessageListener</c>, &lt;50&#160;ms latency). (default: Poll)
    /// </summary>
    public IbmMqReceiveMode ReceiveMode { get; set; } = IbmMqReceiveMode.Poll;

    /// <summary>Concurrent consumer sessions: a number or "auto" (= max(CPU, 2)). Default 1. Topics clamp to 1 (parallel subscriptions would duplicate delivery).</summary>
    // A string so "auto" binds verbatim instead of silently degrading to the int default (В-7).
    public string? ConcurrentConsumers { get; set; }

    /// <summary>Resolved consumer parallelism (see <see cref="ConcurrencyOption"/>).</summary>
    public int ResolvedConcurrentConsumers => ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers");

    /// <summary>MQGET wait interval in milliseconds. 0 = no wait. (default: 5000)</summary>
    public int WaitInterval { get; set; } = 5000;

    /// <summary>
    /// With <c>transacted=true</c> or in batch mode: a message backed out this many times (over the input queue's BOTHRESH) goes to
    /// <see cref="BackoutQueue"/> instead of the route, in the unit of work of its read. 0 = off.
    /// </summary>
    public int BackoutThreshold { get; set; }

    /// <summary>
    /// Queue a poison message goes to (and, in batch mode, a request), over the input queue's BOQNAME; without either, the
    /// queue manager's dead letter queue.
    /// </summary>
    public string? BackoutQueue { get; set; }

    /// <summary>
    /// Pause after a backout, in milliseconds (default 1000): once the consumer backs out a failed message
    /// (<c>transacted=true</c>) or a failed batch, none of its workers starts another MQGET until the pause has passed,
    /// so the message does not come straight back; IBM MQ itself does not delay a backed-out message. 0 = no pause, the
    /// message is read again at once. Poll and batch modes; in listener mode the XMS client sets the tempo and the
    /// option does not act. A worker already waiting in MQGET when another worker backs out is not held back. This
    /// option is redb's addition: Apache Camel has no such option.
    /// </summary>
    public int BackoutDelay { get; set; } = 1000;

    /// <summary>
    /// Apache Camel <c>disableReplyTo</c>: the consumer does not act on a request's reply-to. It sends no reply, and a
    /// batch consumer takes such a message into its batch instead of moving it to the backout queue.
    /// </summary>
    public bool DisableReplyTo { get; set; }

    // ── Batch mode ──

    /// <summary>
    /// Batch mode (Apache Camel <c>batching</c>): the route gets one InOnly exchange whose body is a
    /// <c>List&lt;IMessage&gt;</c> of up to <see cref="MaxBatchMessages"/> messages, read under syncpoint and committed
    /// once after the route (backed out when it fails). Poll receive mode only.
    /// </summary>
    public bool Batching { get; set; }

    /// <summary>Largest number of messages in a batch (default 100). Batch mode only.</summary>
    public int? MaxBatchMessages { get; set; }

    /// <summary>
    /// Batch mode: a batch with messages is sent on once no message came for this many milliseconds, restarted by
    /// every message (default 1000).
    /// </summary>
    public int PollTimeoutMs { get; set; } = 1000;

    /// <summary>Batch mode: a batch is sent on once this many milliseconds have passed since its first message.</summary>
    public int? BatchingIntervalMs { get; set; }

    /// <summary>The default of <see cref="MaxBatchMessages"/>.</summary>
    internal const int DefaultMaxBatchMessages = 100;

    /// <summary>The batch options, or <c>null</c> outside batch mode. Set by <see cref="ResolveBatch"/>.</summary>
    internal BatchOptions? Batch { get; private set; }

    /// <summary>
    /// Resolves the batch options. Fails, naming the endpoint, where batch mode cannot work: a batch option without
    /// <c>batching=true</c>, a value out of range, <c>receiveMode=listener</c> (batches are read with MQGET under
    /// syncpoint) and request-reply (<c>replyTo=true</c>: a batch is one-way). A batch also needs a backout or dead
    /// letter queue, checked when the consumer starts (the queue's BOQNAME and the queue manager's DEADQ count).
    /// </summary>
    internal void ResolveBatch(string endpoint)
    {
        Batch = BatchOptions.Resolve(endpoint, Batching, MaxBatchMessages, PollTimeoutMs, BatchingIntervalMs,
            DefaultMaxBatchMessages);
        if (Batch is null)
            return;
        if (ReceiveMode == IbmMqReceiveMode.Listener)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': batching=true cannot be combined with receiveMode=listener: a batch is read with " +
                "MQGET under syncpoint and committed once. Use receiveMode=poll.");
        if (ReplyTo)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': batching=true cannot be combined with replyTo=true: a batch is one-way (InOnly) " +
                "and nobody would answer a request in it.");
    }

    /// <inheritdoc />
    protected override string? UnknownParameterHint(string name)
        => name.Equals("batchSize", StringComparison.OrdinalIgnoreCase)
            ? "'batchSize' did nothing and is gone; batch mode is batching=true with maxBatchMessages=N, read under " +
              "syncpoint and committed once per batch."
            : null;

    /// <summary>Message selector expression (for topic subscriptions).</summary>
    public string? Selector { get; set; }

    /// <summary>Apply MQGMO_CONVERT on receive. (default: true)</summary>
    public bool Convert { get; set; } = true;

    // ── Producer ─────────────────────────────────────────────────────

    /// <summary>Message persistence mode. (default: AsQDef)</summary>
    public IbmMqPersistence Persistence { get; set; } = IbmMqPersistence.AsQDef;

    /// <summary>Expression override for persistence (resolves to enum name or numeric value).</summary>
    public string? PersistenceExpression { get; set; }

    /// <summary>Message priority. -1 = use queue default. (default: -1)</summary>
    public int Priority { get; set; } = -1;

    /// <summary>Expression override for priority (resolves to int).</summary>
    public string? PriorityExpression { get; set; }

    /// <summary>Message expiry in tenths of a second. -1 = unlimited. (default: -1)</summary>
    public int Expiry { get; set; } = -1;

    /// <summary>Expression override for expiry (resolves to int).</summary>
    public string? ExpiryExpression { get; set; }

    /// <summary>Target client mode — Jms (with MQRFH2) or Mq (raw MQMD). (default: Jms)</summary>
    public IbmMqTargetClient TargetClient { get; set; } = IbmMqTargetClient.Jms;

    /// <summary>Message type for outgoing messages. (default: Datagram)</summary>
    public IbmMqMessageType MessageType { get; set; } = IbmMqMessageType.Datagram;

    /// <summary>Expression override for message type (resolves to enum name or numeric value).</summary>
    public string? MessageTypeExpression { get; set; }

    // ── Transactions ─────────────────────────────────────────────────

    /// <summary>
    /// Consumer: <c>true</c> gets under syncpoint and commits (MQCMIT/MQBACK) with the route. Producer: whether the put
    /// joins the enclosing <c>.Transacted()</c> block. Unset, it follows the block: deferred until the database commits
    /// inside one, put at once outside. <c>true</c> requires a block and fails outside one; <c>false</c> puts at once
    /// even inside one. A request-reply producer (<see cref="ReplyTo"/>) always puts at once and refuses <c>true</c>.
    /// </summary>
    public bool? Transacted { get; set; }

    // DeadLetterQueue/MaxRedeliveries are gone (часть B of the options sweep): both were declared
    // and read by nothing - a second vocabulary for poison handling next to the IMPLEMENTED one,
    // IBM MQ's native BackoutThreshold/BackoutQueue (BOTHRESH/BOQNAME) in the XMS engine.

    // ── RPC (Request/Reply) ──────────────────────────────────────────

    /// <summary>Enable request/reply pattern. (default: false)</summary>
    public bool ReplyTo { get; set; }

    /// <summary>
    /// Apache Camel <c>preserveMessageQos</c>: an ordinary (not request-reply) put keeps the <c>redbIbmMq.ReplyToQueue</c> and
    /// <c>redbIbmMq.ReplyToQueueManager</c> headers as the message's reply-to. Off by default, as in Camel's JMS: a message
    /// consumed with a sender's reply-to and forwarded to this endpoint does not carry that reply-to on, so no consumer
    /// answers into a queue of another system. The correlation id is always carried.
    /// </summary>
    public bool PreserveMessageQos { get; set; }

    /// <summary>Reply-to queue name. If empty, uses dynamic/temporary reply queue.</summary>
    public string? ReplyToQueue { get; set; }

    /// <summary>
    /// Model queue of the temporary reply queue opened when <see cref="ReplyToQueue"/> is empty: IBM MQ's
    /// <c>TEMPMODEL</c>, <c>temporaryModel</c> on its JMS connection factory. With <c>connectionFactory</c> set it is
    /// taken from that factory (<see cref="IbmMqConnectionFactory.TemporaryModel"/>) instead.
    /// (default: SYSTEM.DEFAULT.MODEL.QUEUE)
    /// </summary>
    public string TemporaryModel { get; set; } = IbmMqConnectionFactory.DefaultTemporaryModel;

    /// <summary>Reply-to queue manager. If empty, uses local queue manager.</summary>
    public string? ReplyToQueueManager { get; set; }

    /// <summary>RPC timeout in seconds. (default: 30)</summary>
    public int Timeout { get; set; } = 30;

    /// <summary>How to correlate RPC replies. (default: MsgId)</summary>
    public IbmMqCorrelationPattern CorrelationPattern { get; set; } = IbmMqCorrelationPattern.MsgId;

    // ── SSL/TLS ──────────────────────────────────────────────────────

    /// <summary>SSL CipherSpec name (e.g. TLS_RSA_WITH_AES_256_CBC_SHA256).</summary>
    public string? SslCipherSpec { get; set; }

    /// <summary>SSL certificate label in keystore.</summary>
    public string? SslCertLabel { get; set; }

    /// <summary>Distinguished Name pattern for peer validation.</summary>
    public string? SslPeerName { get; set; }

    /// <summary>Path to the key repository (.kdb file without extension).</summary>
    public string? SslKeyRepository { get; set; }

    /// <summary>Number of bytes before SSL secret key is renegotiated. 0 = disabled.</summary>
    public int SslKeyResetCount { get; set; }

    // ── Advanced ─────────────────────────────────────────────────────

    /// <summary>Coded Character Set ID for message body. (default: 1208 = UTF-8)</summary>
    public int CCSID { get; set; } = 1208;

    /// <summary>
    /// Allow writing the <b>advanced/raw</b> MQMD fields from exchange headers — message type, format,
    /// group id, message sequence number. (default: false, mirrors IBM MQ JMS WMQ_MQMD_WRITE_ENABLED)
    /// <para>The standard JMS-equivalent fields (correlation id, priority, expiry, persistence,
    /// reply-to queue/manager) always forward from headers regardless of this flag.</para>
    /// </summary>
    public bool MqmdWriteEnabled { get; set; }

    /// <summary>Populate all MQMD fields into exchange headers on receive. (default: true)</summary>
    public bool MqmdReadEnabled { get; set; } = true;

    /// <inheritdoc />
    public override void Validate()
    {
        if (string.IsNullOrWhiteSpace(QueueManager))
            throw new ArgumentException("IBM MQ queueManager is required.");

        if (string.IsNullOrWhiteSpace(Host))
            throw new ArgumentException("IBM MQ host is required.");

        if (string.IsNullOrWhiteSpace(Channel))
            throw new ArgumentException("IBM MQ channel is required.");

        if (Port is < 1 or > 65535)
            throw new ArgumentException($"IBM MQ port must be 1–65535, got: {Port}");

        _ = ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers"); // loud on garbage

        if (WaitInterval < 0)
            throw new ArgumentException($"IBM MQ waitInterval must be >= 0, got: {WaitInterval}");

        if (BackoutDelay < 0)
            throw new ArgumentException($"IBM MQ backoutDelay must be >= 0, got: {BackoutDelay}");

        if (Timeout < 1)
            throw new ArgumentException($"IBM MQ rpc timeout must be >= 1, got: {Timeout}");

        // An IBM MQ object name: 1 to 48 characters.
        if (string.IsNullOrWhiteSpace(TemporaryModel) || TemporaryModel.Length > 48)
            throw new ArgumentException(
                $"IBM MQ temporaryModel must be a queue name of 1 to 48 characters, got: '{TemporaryModel}'");
    }
}
