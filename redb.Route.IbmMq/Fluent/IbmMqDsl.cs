using System.Text;
using redb.Route.Abstractions;

namespace redb.Route.IbmMq;

/// <summary>
/// Fluent API for IBM MQ endpoints.
/// <example><code>
/// .From(Wmq.Queue("DEV.QUEUE.1").Host("mq-host").QueueManager("QM1").Channel("DEV.APP.SVRCONN"))
/// .To(Wmq.Queue("ORDERS.OUT").Host("mq-host").Persistent())
/// .From(Wmq.Topic("EVENTS/ORDER").Host("mq-host").QueueManager("QM1"))
/// </code></example>
/// </summary>
public static class Wmq
{
    /// <summary>Creates an IBM MQ queue endpoint.</summary>
    public static IbmMqBuilder Queue(string name) => new(name, IbmMqDestinationType.Queue);

    /// <summary>Creates an IBM MQ topic endpoint.</summary>
    public static IbmMqBuilder Topic(string name) => new(name, IbmMqDestinationType.Topic);
}

/// <summary>
/// Fluent builder for IBM MQ endpoint URIs.
/// </summary>
public sealed class IbmMqBuilder
{
    private readonly string _destination;
    private readonly IbmMqDestinationType _destType;

    // Connection
    private string? _connectionFactory;
    private string? _host;
    private int? _port;
    private string? _channel;
    private string? _queueManager;
    private string? _user;
    private string? _password;
    private string? _clientId;

    // Consumer
    private IbmMqReceiveMode? _receiveMode;
    private string? _concurrentConsumers;
    private int? _waitInterval;
    private bool _batching;
    private int? _maxBatchMessages;
    private int? _pollTimeoutMs;
    private int? _batchingIntervalMs;
    private bool _disableReplyTo;
    private int? _backoutThreshold;
    private string? _backoutQueue;
    private int? _backoutDelay;
    private string? _selector;
    private bool? _convert;

    // Producer
    private IbmMqPersistence? _persistence;
    private string? _persistenceExpr;
    private string? _priority;
    private string? _expiry;
    private IbmMqTargetClient? _targetClient;
    private IbmMqMessageType? _messageType;
    private string? _messageTypeExpr;

    // Transactions
    private bool? _transacted;

    // Dead Letter

    // RPC
    private bool _replyTo;
    private bool _preserveMessageQos;
    private string? _replyToQueue;
    private string? _replyToQueueManager;
    private string? _temporaryModel;
    private int? _timeout;
    private IbmMqCorrelationPattern? _correlationPattern;

    // SSL
    private string? _sslCipherSpec;
    private string? _sslCertLabel;
    private string? _sslPeerName;
    private string? _sslKeyRepository;
    private int? _sslKeyResetCount;

    // Advanced
    private int? _ccsid;
    private bool? _mqmdWriteEnabled;
    private bool? _mqmdReadEnabled;

    internal IbmMqBuilder(string destination, IbmMqDestinationType destType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        _destination = destination;
        _destType = destType;
    }

    // ── Connection ────────────────────────────────────────────────────

    /// <summary>Use a named connection factory registered in DI.</summary>
    public IbmMqBuilder ConnectionFactory(string name) { _connectionFactory = name; return this; }

    /// <summary>Queue manager hostname. Default "localhost".</summary>
    public IbmMqBuilder Host(string host) { _host = host; return this; }

    /// <summary>MQ listener port. Default 1414.</summary>
    public IbmMqBuilder Port(int port) { _port = port; return this; }

    /// <summary>Server-connection channel. Default "DEV.APP.SVRCONN".</summary>
    public IbmMqBuilder Channel(string channel) { _channel = channel; return this; }

    /// <summary>Queue manager name. Default "QM1".</summary>
    public IbmMqBuilder QueueManager(string qm) { _queueManager = qm; return this; }

    /// <summary>Authentication user.</summary>
    public IbmMqBuilder User(string user) { _user = user; return this; }

    /// <summary>Authentication password.</summary>
    public IbmMqBuilder Password(string password) { _password = password; return this; }

    /// <summary>Client identifier for connection tracking.</summary>
    public IbmMqBuilder ClientId(string id) { _clientId = id; return this; }

    // ── Consumer ──────────────────────────────────────────────────────

    /// <summary>
    /// Receive strategy: <see cref="IbmMqReceiveMode.Poll"/> (synchronous MQGET-WAIT, default) or
    /// <see cref="IbmMqReceiveMode.Listener"/> (event-driven XMS push, &lt;50&#160;ms latency).
    /// </summary>
    public IbmMqBuilder ReceiveMode(IbmMqReceiveMode mode) { _receiveMode = mode; return this; }

    /// <summary>Shortcut for <c>ReceiveMode(IbmMqReceiveMode.Listener)</c> — event-driven XMS receive.</summary>
    public IbmMqBuilder Listener() { _receiveMode = IbmMqReceiveMode.Listener; return this; }

    /// <summary>Number of concurrent consumers. Default 1.</summary>
    public IbmMqBuilder ConcurrentConsumers(int count) { _concurrentConsumers = count.ToString(); return this; }

    /// <summary>Consumer parallelism as a string: a number or "auto" (= max(CPU, 2)).</summary>
    public IbmMqBuilder ConcurrentConsumers(string count) { _concurrentConsumers = count; return this; }

    /// <summary>MQGET wait interval in milliseconds. Default 5000.</summary>
    public IbmMqBuilder WaitInterval(int ms) { _waitInterval = ms; return this; }

    /// <summary>Batch mode (<c>batching=true</c>): the route gets the messages as a <c>List&lt;IMessage&gt;</c>, read under syncpoint.</summary>
    public IbmMqBuilder Batching() { _batching = true; return this; }

    /// <summary>Largest number of messages in a batch (<c>maxBatchMessages</c>, default 100).</summary>
    public IbmMqBuilder MaxBatchMessages(int max) { _maxBatchMessages = max; return this; }

    /// <summary>Idle timeout of a batch in milliseconds (<c>pollTimeoutMs</c>, default 1000).</summary>
    public IbmMqBuilder PollTimeoutMs(int ms) { _pollTimeoutMs = ms; return this; }

    /// <summary>Hard limit of a batch in milliseconds from its first message (<c>batchingIntervalMs</c>).</summary>
    public IbmMqBuilder BatchingIntervalMs(int ms) { _batchingIntervalMs = ms; return this; }

    /// <summary>The consumer ignores a request's reply-to (Apache Camel <c>disableReplyTo</c>): no reply, and a batch takes it.</summary>
    public IbmMqBuilder DisableReplyTo() { _disableReplyTo = true; return this; }

    /// <summary>Backout threshold before routing to backout queue.</summary>
    public IbmMqBuilder BackoutThreshold(int threshold) { _backoutThreshold = threshold; return this; }

    /// <summary>Backout (poison message) queue name.</summary>
    public IbmMqBuilder BackoutQueue(string queue) { _backoutQueue = queue; return this; }

    /// <summary>
    /// Pause after a backout in milliseconds (default 1000, 0 = none): no worker of the consumer reads again until it
    /// has passed. Poll and batch modes. redb's addition, not in Apache Camel.
    /// </summary>
    public IbmMqBuilder BackoutDelay(int ms) { _backoutDelay = ms; return this; }

    /// <summary>Message selector expression.</summary>
    public IbmMqBuilder Selector(string selector) { _selector = selector; return this; }

    /// <summary>Apply MQGMO_CONVERT on receive. Default true.</summary>
    public IbmMqBuilder Convert(bool convert = true) { _convert = convert; return this; }

    // ── Producer ──────────────────────────────────────────────────────

    /// <summary>Set messages as persistent.</summary>
    public IbmMqBuilder Persistent() { _persistence = IbmMqPersistence.Persistent; return this; }

    /// <summary>Set messages as non-persistent.</summary>
    public IbmMqBuilder NonPersistent() { _persistence = IbmMqPersistence.NonPersistent; return this; }

    /// <summary>Message persistence mode.</summary>
    public IbmMqBuilder Persistence(IbmMqPersistence mode) { _persistence = mode; return this; }

    /// <summary>Message persistence from an expression (resolves to enum name or numeric value).</summary>
    public IbmMqBuilder Persistence(IExpression expr) { _persistenceExpr = expr.ToTemplateString(); return this; }

    /// <summary>Message priority (0–9). -1 = queue default.</summary>
    public IbmMqBuilder Priority(int priority) { _priority = priority.ToString(); return this; }

    /// <summary>Message priority from an expression.</summary>
    public IbmMqBuilder Priority(IExpression expr) { _priority = expr.ToTemplateString(); return this; }

    /// <summary>Message expiry in tenths of a second. -1 = unlimited.</summary>
    public IbmMqBuilder Expiry(int tenthsOfSecond) { _expiry = tenthsOfSecond.ToString(); return this; }

    /// <summary>Message expiry from an expression.</summary>
    public IbmMqBuilder Expiry(IExpression expr) { _expiry = expr.ToTemplateString(); return this; }

    /// <summary>Target client mode — Jms (with RFH2) or Mq (raw MQMD).</summary>
    public IbmMqBuilder TargetClient(IbmMqTargetClient client) { _targetClient = client; return this; }

    /// <summary>Message type for outgoing messages.</summary>
    public IbmMqBuilder MessageType(IbmMqMessageType type) { _messageType = type; return this; }

    /// <summary>Message type from an expression (resolves to enum name or numeric value).</summary>
    public IbmMqBuilder MessageType(IExpression expr) { _messageTypeExpr = expr.ToTemplateString(); return this; }

    // ── Transactions ──────────────────────────────────────────────────

    /// <summary>Enable local MQ transactions.</summary>
    public IbmMqBuilder Transacted() { _transacted = true; return this; }

    /// <summary>
    /// Sets <c>transacted</c> explicitly. <c>false</c> sends at once even inside a <c>.Transacted()</c> block, outside its
    /// transaction; left unset, a producer follows the block.
    /// </summary>
    public IbmMqBuilder Transacted(bool value) { _transacted = value; return this; }

    // DeadLetterQueue/MaxRedeliveries verbs removed (часть B of the options sweep): a second,
    // dead vocabulary for poison handling - the implemented one is IBM MQ's native
    // BackoutThreshold/BackoutQueue pair (BOTHRESH/BOQNAME), see .BackoutThreshold().

    // ── RPC ───────────────────────────────────────────────────────────

    /// <summary>Enable request/reply pattern.</summary>
    public IbmMqBuilder ReplyTo() { _replyTo = true; return this; }

    /// <summary>
    /// Keep the reply-to headers as the reply-to of an ordinary send (Apache Camel <c>preserveMessageQos</c>); without it a
    /// forwarded sender's reply-to is not carried on.
    /// </summary>
    public IbmMqBuilder PreserveMessageQos() { _preserveMessageQos = true; return this; }

    /// <summary>Reply-to queue name (if not using dynamic temporary queue).</summary>
    public IbmMqBuilder ReplyToQueue(string queue) { _replyToQueue = queue; _replyTo = true; return this; }

    /// <summary>Reply-to queue manager.</summary>
    public IbmMqBuilder ReplyToQueueManager(string qm) { _replyToQueueManager = qm; return this; }

    /// <summary>
    /// Model queue of the dynamic reply queue (IBM MQ <c>TEMPMODEL</c>). Default SYSTEM.DEFAULT.MODEL.QUEUE; the
    /// developer image grants its <c>app</c> user DEV.APP.MODEL.QUEUE.
    /// </summary>
    public IbmMqBuilder TemporaryModel(string modelQueue) { _temporaryModel = modelQueue; return this; }

    /// <summary>RPC timeout in seconds. Default 30.</summary>
    public IbmMqBuilder Timeout(int seconds) { _timeout = seconds; return this; }

    /// <summary>RPC correlation pattern — MsgId or CorrelId.</summary>
    public IbmMqBuilder CorrelationPattern(IbmMqCorrelationPattern pattern) { _correlationPattern = pattern; return this; }

    // ── SSL ───────────────────────────────────────────────────────────

    /// <summary>SSL CipherSpec name.</summary>
    public IbmMqBuilder SslCipherSpec(string cipher) { _sslCipherSpec = cipher; return this; }

    /// <summary>SSL certificate label.</summary>
    public IbmMqBuilder SslCertLabel(string label) { _sslCertLabel = label; return this; }

    /// <summary>SSL peer name (DN pattern).</summary>
    public IbmMqBuilder SslPeerName(string peerName) { _sslPeerName = peerName; return this; }

    /// <summary>SSL key repository path (without .kdb extension).</summary>
    public IbmMqBuilder SslKeyRepository(string path) { _sslKeyRepository = path; return this; }

    /// <summary>SSL key reset count in bytes.</summary>
    public IbmMqBuilder SslKeyResetCount(int bytes) { _sslKeyResetCount = bytes; return this; }

    // ── Advanced ──────────────────────────────────────────────────────

    /// <summary>Coded Character Set ID. Default 1208 (UTF-8).</summary>
    public IbmMqBuilder CCSID(int ccsid) { _ccsid = ccsid; return this; }

    /// <summary>Allow writing MQMD fields from exchange headers.</summary>
    public IbmMqBuilder MqmdWriteEnabled(bool enabled = true) { _mqmdWriteEnabled = enabled; return this; }

    /// <summary>Read all MQMD fields into exchange headers. Default true.</summary>
    public IbmMqBuilder MqmdReadEnabled(bool enabled = true) { _mqmdReadEnabled = enabled; return this; }

    // ── Build ─────────────────────────────────────────────────────────

    /// <summary>Builds the IBM MQ endpoint URI string.</summary>
    public string Build()
    {
        var sb = new StringBuilder();
        sb.Append("wmq:");
        sb.Append(_destination);

        var sep = '?';

        void Append(string key, string value)
        {
            sb.Append(sep); sb.Append(key); sb.Append('=');
            sb.Append(Uri.EscapeDataString(value)); sep = '&';
        }

        void AppendIf(string key, string? value) { if (value != null) Append(key, value); }
        void AppendBool(string key, bool value) { if (value) Append(key, "true"); }
        void AppendBoolExplicit(string key, bool? value)
        {
            if (value.HasValue) Append(key, value.Value.ToString().ToLowerInvariant());
        }
        void AppendInt(string key, int? value) { if (value.HasValue) Append(key, value.Value.ToString()); }
        void AppendIntOrExpression(string key, string? value)
        {
            if (value is null) return;
            if (value.Contains("${"))
                Append(key + "Expression", value);
            else
                Append(key, value);
        }

        // Destination type (only if topic — queue is default)
        if (_destType == IbmMqDestinationType.Topic)
            Append("destinationType", "Topic");

        // Connection
        AppendIf("connectionFactory", _connectionFactory);
        AppendIf("host", _host);
        AppendInt("port", _port);
        AppendIf("channel", _channel);
        AppendIf("queueManager", _queueManager);
        AppendIf("user", _user);
        AppendIf("password", _password);
        AppendIf("clientId", _clientId);

        // Consumer
        if (_receiveMode.HasValue)
            Append("receiveMode", _receiveMode.Value.ToString());
        AppendIf("concurrentConsumers", _concurrentConsumers);
        AppendInt("waitInterval", _waitInterval);
        AppendBool("batching", _batching);
        AppendInt("maxBatchMessages", _maxBatchMessages);
        AppendInt("pollTimeoutMs", _pollTimeoutMs);
        AppendInt("batchingIntervalMs", _batchingIntervalMs);
        AppendBool("disableReplyTo", _disableReplyTo);
        AppendInt("backoutThreshold", _backoutThreshold);
        AppendInt("backoutDelay", _backoutDelay);
        AppendIf("backoutQueue", _backoutQueue);
        AppendIf("selector", _selector);
        AppendBoolExplicit("convert", _convert);

        // Producer
        if (_persistence.HasValue)
            Append("persistence", _persistence.Value.ToString());
        if (_persistenceExpr is not null)
            Append("persistenceExpression", _persistenceExpr);
        AppendIntOrExpression("priority", _priority);
        AppendIntOrExpression("expiry", _expiry);
        if (_targetClient.HasValue)
            Append("targetClient", _targetClient.Value.ToString());
        if (_messageType.HasValue)
            Append("messageType", _messageType.Value.ToString());
        if (_messageTypeExpr is not null)
            Append("messageTypeExpression", _messageTypeExpr);

        // Transactions
        if (_transacted is { } transacted) Append("transacted", transacted ? "true" : "false");

        // Dead Letter

        // RPC
        AppendBool("replyTo", _replyTo);
        AppendBool("preserveMessageQos", _preserveMessageQos);
        AppendIf("replyToQueue", _replyToQueue);
        AppendIf("replyToQueueManager", _replyToQueueManager);
        AppendIf("temporaryModel", _temporaryModel);
        AppendInt("timeout", _timeout);
        if (_correlationPattern.HasValue)
            Append("correlationPattern", _correlationPattern.Value.ToString());

        // SSL
        AppendIf("sslCipherSpec", _sslCipherSpec);
        AppendIf("sslCertLabel", _sslCertLabel);
        AppendIf("sslPeerName", _sslPeerName);
        AppendIf("sslKeyRepository", _sslKeyRepository);
        AppendInt("sslKeyResetCount", _sslKeyResetCount);

        // Advanced
        AppendInt("cCSID", _ccsid);
        AppendBoolExplicit("mqmdWriteEnabled", _mqmdWriteEnabled);
        AppendBoolExplicit("mqmdReadEnabled", _mqmdReadEnabled);

        return sb.ToString();
    }

    /// <summary>Implicit conversion to URI string.</summary>
    public static implicit operator string(IbmMqBuilder b) => b.Build();

    /// <inheritdoc/>
    public override string ToString() => Build();
}
