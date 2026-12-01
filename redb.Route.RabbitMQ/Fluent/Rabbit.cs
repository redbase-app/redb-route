using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Expressions;

namespace redb.Route.RabbitMQ;

/// <summary>
/// Fluent API for RabbitMQ endpoints.
/// <example><code>
/// .From(Rabbit.Queue("orders").Host("broker1").Exchange("exchange", "topic").RoutingKey("order.*"))
/// .To(Rabbit.Queue("notifications").Host("broker1").Declare())
/// </code></example>
/// </summary>
public static class Rabbit
{
    /// <summary>Creates a RabbitMQ endpoint for the given queue name.</summary>
    public static RabbitBuilder Queue(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException(
                "A queue name is required. For an endpoint on an exchange without a queue name (a producer that publishes "
                + "to the exchange, a consumer on a temporary queue of its own) use Rabbit.Exchange(name, type).",
                nameof(name));
        return new RabbitBuilder(name);
    }

    /// <summary>
    /// Creates a RabbitMQ endpoint on an exchange, without a queue name (<c>rabbitmq:?exchange=...</c>). A producer
    /// publishes to the exchange with the routing key. A consumer reads a temporary queue of its own (exclusive,
    /// auto-delete) that the broker names and that is bound to the exchange, so every consumer of a fanout exchange
    /// gets its copy of each message; it needs <see cref="RabbitBuilder.Declare"/>, and fails at start without it.
    /// </summary>
    /// <param name="name">Exchange name (template string, supports <c>${...}</c>).</param>
    /// <param name="type">Exchange type: direct, topic, fanout or headers.</param>
    public static RabbitBuilder Exchange(string name, string? type = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new RabbitBuilder(string.Empty).Exchange(name, type);
    }
}

/// <summary>
/// Fluent builder for RabbitMQ endpoint URIs.
/// </summary>
public sealed class RabbitBuilder
{
    private readonly string _queue;

    // Connection
    private string? _host;
    private string? _port;
    private string? _username;
    private string? _password;
    private string? _virtualHost;
    private string? _connectionFactory;
    private string? _clientName;

    // Exchange
    private string? _exchange;
    private string? _exchangeType;
    private bool? _exchangeDurable;
    private bool? _exchangeAutoDelete;
    private bool _declare;

    // Queue
    private bool? _durable;
    private bool _autoDelete;
    private bool _exclusive;
    private string? _routingKey;

    // Message
    private string? _contentType;
    private string? _messageTtl;
    private string? _expires;

    // Consumer
    private string? _concurrentConsumers;
    private string? _prefetchCount;
    private AckMode? _ackMode;
    private int? _maximumRetryAttempts;
    private int? _retryDelay;
    private bool? _rejectAndDontRequeue;
    private bool _disableReplyTo;
    private bool _batching;
    private int? _maxBatchMessages;
    private int? _pollTimeoutMs;
    private int? _batchingIntervalMs;
    private bool? _transacted;
    private bool? _mandatory;
    private bool _publisherConnection;
    private bool _replyTo;
    private bool _preserveMessageQos;
    private string? _timeout;
    private string? _confirmTimeout;

    // Queue limits
    private string? _maxLength;
    private string? _maxLengthBytes;
    private string? _overflow;
    private string? _deadLetterExchange;
    private string? _deadLetterRoutingKey;
    private string? _queueType;
    private string? _maxPriority;

    // Connection settings
    private bool? _automaticRecovery;
    private bool? _topologyRecoveryEnabled;
    private string? _recoveryInterval;
    private string? _heartbeat;
    private string? _connectionTimeout;
    private string? _socketReadTimeout;
    private string? _socketWriteTimeout;
    private string? _continuationTimeout;
    private string? _consumerDispatchConcurrency;

    // SSL
    private bool _ssl;
    private string? _sslServerName;
    private string? _sslCertPath;
    private string? _sslCertPassword;
    private string? _sslCaCertPath;
    private System.Security.Authentication.SslProtocols _sslProtocols;
    private System.Security.Cryptography.X509Certificates.X509RevocationMode _revocationMode;
    private bool _revocationSoftFail;
    private RabbitMQAuthMechanism _authMechanism;

    // The entry points check the name: Rabbit.Queue requires one, Rabbit.Exchange passes none.
    internal RabbitBuilder(string queue) => _queue = queue;

    // ── Connection ────────────────────────────────────────────────────

    /// <summary>Broker hostname. Default "localhost".</summary>
    public RabbitBuilder Host(IExpression host) { _host = host.ToTemplateString(); return this; }
    /// <summary>Broker hostname (template string, supports <c>${...}</c>). Default "localhost".</summary>
    public RabbitBuilder Host(string host) { _host = host; return this; }

    /// <summary>Broker port. Default 5672.</summary>
    public RabbitBuilder Port(int port) { _port = port.ToString(); return this; }
    /// <summary>Broker port from an expression.</summary>
    public RabbitBuilder Port(IExpression port) { _port = port.ToTemplateString(); return this; }

    /// <summary>Username. Default "guest".</summary>
    public RabbitBuilder Username(IExpression username) { _username = username.ToTemplateString(); return this; }
    /// <summary>Username (template string, supports <c>${...}</c>). Default "guest".</summary>
    public RabbitBuilder Username(string username) { _username = username; return this; }

    /// <summary>Password. Default "guest".</summary>
    public RabbitBuilder Password(IExpression password) { _password = password.ToTemplateString(); return this; }
    /// <summary>Password (template string, supports <c>${...}</c>). Default "guest".</summary>
    public RabbitBuilder Password(string password) { _password = password; return this; }

    /// <summary>Virtual host. Default "/".</summary>
    public RabbitBuilder VirtualHost(IExpression vhost) { _virtualHost = vhost.ToTemplateString(); return this; }
    /// <summary>Virtual host (template string, supports <c>${...}</c>). Default "/".</summary>
    public RabbitBuilder VirtualHost(string vhost) { _virtualHost = vhost; return this; }

    /// <summary>Use a named connection factory registered in DI.</summary>
    public RabbitBuilder ConnectionFactory(IExpression name) { _connectionFactory = name.ToTemplateString(); return this; }
    /// <summary>Use a named connection factory registered in DI (template string, supports <c>${...}</c>).</summary>
    public RabbitBuilder ConnectionFactory(string name) { _connectionFactory = name; return this; }

    /// <summary>Client connection name. Default "redb.Route".</summary>
    public RabbitBuilder ClientName(IExpression name) { _clientName = name.ToTemplateString(); return this; }
    /// <summary>Client connection name (template string, supports <c>${...}</c>). Default "redb.Route".</summary>
    public RabbitBuilder ClientName(string name) { _clientName = name; return this; }

    // ── Exchange ──────────────────────────────────────────────────────

    /// <summary>Exchange name and optionally type (direct, topic, fanout, headers).</summary>
    public RabbitBuilder Exchange(IExpression name, string? type = null)
    {
        _exchange = name.ToTemplateString(); if (type != null) _exchangeType = type; return this;
    }
    /// <summary>Exchange name (template string, supports <c>${...}</c>) and optionally type.</summary>
    public RabbitBuilder Exchange(string name, string? type = null)
    {
        _exchange = name; if (type != null) _exchangeType = type; return this;
    }

    /// <summary>Exchange durability. Default true.</summary>
    public RabbitBuilder ExchangeDurable(bool durable = true) { _exchangeDurable = durable; return this; }

    /// <summary>Exchange auto-delete when last consumer unsubscribes.</summary>
    public RabbitBuilder ExchangeAutoDelete() { _exchangeAutoDelete = true; return this; }

    /// <summary>Declare exchange and queue on startup.</summary>
    public RabbitBuilder Declare() { _declare = true; return this; }

    // ── Queue ─────────────────────────────────────────────────────────

    /// <summary>Queue durability. Default true.</summary>
    public RabbitBuilder Durable(bool durable = true) { _durable = durable; return this; }

    /// <summary>Auto-delete queue.</summary>
    public RabbitBuilder AutoDelete() { _autoDelete = true; return this; }

    /// <summary>Exclusive queue (only this connection).</summary>
    public RabbitBuilder Exclusive() { _exclusive = true; return this; }

    /// <summary>Routing key for binding.</summary>
    public RabbitBuilder RoutingKey(IExpression key) { _routingKey = key.ToTemplateString(); return this; }
    /// <summary>Routing key (template string, supports <c>${...}</c> for a per-message key).</summary>
    public RabbitBuilder RoutingKey(string key) { _routingKey = key; return this; }

    // ── Message ───────────────────────────────────────────────────────

    /// <summary>Content type. Default "application/json".</summary>
    public RabbitBuilder ContentType(string type) { _contentType = type; return this; }

    /// <summary>Per-message TTL in milliseconds.</summary>
    public RabbitBuilder MessageTtl(int ms) { _messageTtl = ms.ToString(); return this; }
    /// <summary>Per-message TTL from an expression.</summary>
    public RabbitBuilder MessageTtl(IExpression ms) { _messageTtl = ms.ToTemplateString(); return this; }

    /// <summary>Queue expires (auto-delete) after ms of inactivity. 0 = never.</summary>
    public RabbitBuilder Expires(int ms) { _expires = ms.ToString(); return this; }
    /// <summary>Queue expiry from an expression.</summary>
    public RabbitBuilder Expires(IExpression ms) { _expires = ms.ToTemplateString(); return this; }

    // ── Consumer ──────────────────────────────────────────────────────

    /// <summary>Number of concurrent consumers. Default 1.</summary>
    public RabbitBuilder ConcurrentConsumers(int count) { _concurrentConsumers = count.ToString(); return this; }

    /// <summary>Consumer parallelism as a string: a number or "auto" (= max(CPU, 2)).</summary>
    public RabbitBuilder ConcurrentConsumers(string count) { _concurrentConsumers = count; return this; }
    /// <summary>Concurrent consumers from an expression.</summary>
    public RabbitBuilder ConcurrentConsumers(IExpression count) { _concurrentConsumers = count.ToTemplateString(); return this; }

    /// <summary>Prefetch count. Default 10.</summary>
    public RabbitBuilder PrefetchCount(ushort count) { _prefetchCount = count.ToString(); return this; }
    /// <summary>Prefetch count from an expression.</summary>
    public RabbitBuilder PrefetchCount(IExpression count) { _prefetchCount = count.ToTemplateString(); return this; }

    /// <summary>
    /// When the delivery is settled. <see cref="Core.AckMode.Auto"/>: the broker settles it on hand-off
    /// (at-most-once), a failed turn does not requeue it. Default <see cref="Core.AckMode.Manual"/> (at-least-once).
    /// Auto cannot be combined with <see cref="Transacted()"/>.
    /// </summary>
    public RabbitBuilder AckMode(AckMode mode) { _ackMode = mode; return this; }

    /// <summary>Attempts on a failed delivery, the first included (Apache Camel <c>maximumRetryAttempts</c>, default 5).</summary>
    public RabbitBuilder MaximumRetryAttempts(int attempts) { _maximumRetryAttempts = attempts; return this; }

    /// <summary>Milliseconds between two attempts on a failed delivery (Apache Camel <c>retryDelay</c>, default 1000).</summary>
    public RabbitBuilder RetryDelay(int milliseconds) { _retryDelay = milliseconds; return this; }

    /// <summary>
    /// Whether a delivery that failed every attempt is rejected without requeue, to the dead letter exchange (Apache Camel
    /// <c>rejectAndDontRequeue</c>, default <c>true</c>), or requeued.
    /// </summary>
    public RabbitBuilder RejectAndDontRequeue(bool value) { _rejectAndDontRequeue = value; return this; }

    /// <summary>The consumer ignores a delivery's reply-to (Apache Camel <c>disableReplyTo</c>): no reply, and a batch takes it.</summary>
    public RabbitBuilder DisableReplyTo() { _disableReplyTo = true; return this; }

    /// <summary>Batch mode (<c>batching=true</c>): the route gets the deliveries as a <c>List&lt;IMessage&gt;</c>.</summary>
    public RabbitBuilder Batching() { _batching = true; return this; }

    /// <summary>Largest number of deliveries in a batch (<c>maxBatchMessages</c>, default and maximum <c>prefetchCount</c>).</summary>
    public RabbitBuilder MaxBatchMessages(int max) { _maxBatchMessages = max; return this; }

    /// <summary>Idle timeout of a batch in milliseconds (<c>pollTimeoutMs</c>, default 1000).</summary>
    public RabbitBuilder PollTimeoutMs(int ms) { _pollTimeoutMs = ms; return this; }

    /// <summary>Hard limit of a batch in milliseconds from its first delivery (<c>batchingIntervalMs</c>).</summary>
    public RabbitBuilder BatchingIntervalMs(int ms) { _batchingIntervalMs = ms; return this; }

    /// <summary>Enable transacted channel.</summary>
    public RabbitBuilder Transacted() { _transacted = true; return this; }

    /// <summary>
    /// Sets <c>transacted</c> explicitly. <c>false</c> sends at once even inside a <c>.Transacted()</c> block, outside its
    /// transaction; left unset, a producer follows the block.
    /// </summary>
    public RabbitBuilder Transacted(bool value) { _transacted = value; return this; }

    /// <summary>Set mandatory flag on published messages.</summary>
    public RabbitBuilder Mandatory() { _mandatory = true; return this; }

    /// <summary>
    /// Publish over a connection of its own: this endpoint's sends and its consumer's RPC replies go over a second
    /// connection with the same settings, so the broker blocking publishers cannot stop consumers from acking.
    /// </summary>
    public RabbitBuilder PublisherConnection() { _publisherConnection = true; return this; }

    /// <summary>Enable request-reply with temporary reply queue.</summary>
    public RabbitBuilder ReplyTo() { _replyTo = true; return this; }

    /// <summary>
    /// Keep the <c>ReplyTo</c> header as the reply-to of an ordinary send (Apache Camel <c>preserveMessageQos</c>); without it
    /// a forwarded sender's reply-to is not carried on.
    /// </summary>
    public RabbitBuilder PreserveMessageQos() { _preserveMessageQos = true; return this; }

    /// <summary>Consumer/producer timeout in seconds. Default 60.</summary>
    public RabbitBuilder Timeout(int seconds) { _timeout = seconds.ToString(); return this; }
    /// <summary>Timeout from an expression.</summary>
    public RabbitBuilder Timeout(IExpression seconds) { _timeout = seconds.ToTemplateString(); return this; }

    /// <summary>
    /// How long a send may take until the broker has taken it, in milliseconds. Default 5000. A send to a broker that
    /// blocks its publishers fails with <see cref="RabbitMQPublishTimeoutException"/> when it expires.
    /// </summary>
    public RabbitBuilder ConfirmTimeout(int milliseconds) { _confirmTimeout = milliseconds.ToString(); return this; }
    /// <summary>Confirm timeout from an expression.</summary>
    public RabbitBuilder ConfirmTimeout(IExpression milliseconds) { _confirmTimeout = milliseconds.ToTemplateString(); return this; }

    // ── Queue limits ──────────────────────────────────────────────────

    /// <summary>Max queue length (number of messages).</summary>
    public RabbitBuilder MaxLength(int max) { _maxLength = max.ToString(); return this; }
    /// <summary>Max queue length from an expression.</summary>
    public RabbitBuilder MaxLength(IExpression max) { _maxLength = max.ToTemplateString(); return this; }

    /// <summary>Max queue size in bytes.</summary>
    public RabbitBuilder MaxLengthBytes(int max) { _maxLengthBytes = max.ToString(); return this; }
    /// <summary>Max queue size from an expression.</summary>
    public RabbitBuilder MaxLengthBytes(IExpression max) { _maxLengthBytes = max.ToTemplateString(); return this; }

    /// <summary>Overflow strategy: "drop-head", "reject-publish", "reject-publish-dlx".</summary>
    public RabbitBuilder Overflow(string policy) { _overflow = policy; return this; }

    /// <summary>Dead letter exchange name.</summary>
    public RabbitBuilder DeadLetterExchange(IExpression exchange) { _deadLetterExchange = exchange.ToTemplateString(); return this; }
    /// <summary>Dead letter exchange name (template string, supports <c>${...}</c>).</summary>
    public RabbitBuilder DeadLetterExchange(string exchange) { _deadLetterExchange = exchange; return this; }

    /// <summary>Dead letter routing key.</summary>
    public RabbitBuilder DeadLetterRoutingKey(IExpression key) { _deadLetterRoutingKey = key.ToTemplateString(); return this; }
    /// <summary>Dead letter routing key (template string, supports <c>${...}</c>).</summary>
    public RabbitBuilder DeadLetterRoutingKey(string key) { _deadLetterRoutingKey = key; return this; }

    /// <summary>Queue type: "classic", "quorum", "stream".</summary>
    public RabbitBuilder QueueType(string type) { _queueType = type; return this; }

    /// <summary>Max priority level. Default 0 (disabled).</summary>
    public RabbitBuilder MaxPriority(int priority) { _maxPriority = priority.ToString(); return this; }
    /// <summary>Max priority from an expression.</summary>
    public RabbitBuilder MaxPriority(IExpression priority) { _maxPriority = priority.ToTemplateString(); return this; }

    // ── Connection settings ───────────────────────────────────────────

    /// <summary>Enable automatic connection recovery. Default true.</summary>
    public RabbitBuilder AutomaticRecovery(bool enabled = true) { _automaticRecovery = enabled; return this; }

    /// <summary>Enable topology recovery. Default true.</summary>
    public RabbitBuilder TopologyRecoveryEnabled(bool enabled = true) { _topologyRecoveryEnabled = enabled; return this; }

    /// <summary>Recovery interval in seconds. Default 5.</summary>
    public RabbitBuilder RecoveryInterval(int seconds) { _recoveryInterval = seconds.ToString(); return this; }
    /// <summary>Recovery interval from an expression.</summary>
    public RabbitBuilder RecoveryInterval(IExpression seconds) { _recoveryInterval = seconds.ToTemplateString(); return this; }

    /// <summary>Heartbeat interval in seconds. Default 60.</summary>
    public RabbitBuilder Heartbeat(int seconds) { _heartbeat = seconds.ToString(); return this; }
    /// <summary>Heartbeat interval from an expression.</summary>
    public RabbitBuilder Heartbeat(IExpression seconds) { _heartbeat = seconds.ToTemplateString(); return this; }

    /// <summary>Connection timeout in seconds. Default 60.</summary>
    public RabbitBuilder ConnectionTimeout(int seconds) { _connectionTimeout = seconds.ToString(); return this; }
    /// <summary>Connection timeout from an expression.</summary>
    public RabbitBuilder ConnectionTimeout(IExpression seconds) { _connectionTimeout = seconds.ToTemplateString(); return this; }

    /// <summary>Socket read timeout in seconds. Default 30.</summary>
    public RabbitBuilder SocketReadTimeout(int seconds) { _socketReadTimeout = seconds.ToString(); return this; }
    /// <summary>Socket read timeout from an expression.</summary>
    public RabbitBuilder SocketReadTimeout(IExpression seconds) { _socketReadTimeout = seconds.ToTemplateString(); return this; }

    /// <summary>Socket write timeout in seconds. Default 30.</summary>
    public RabbitBuilder SocketWriteTimeout(int seconds) { _socketWriteTimeout = seconds.ToString(); return this; }
    /// <summary>Socket write timeout from an expression.</summary>
    public RabbitBuilder SocketWriteTimeout(IExpression seconds) { _socketWriteTimeout = seconds.ToTemplateString(); return this; }

    /// <summary>Continuation timeout in seconds. Default 30.</summary>
    public RabbitBuilder ContinuationTimeout(int seconds) { _continuationTimeout = seconds.ToString(); return this; }
    /// <summary>Continuation timeout from an expression.</summary>
    public RabbitBuilder ContinuationTimeout(IExpression seconds) { _continuationTimeout = seconds.ToTemplateString(); return this; }

    /// <summary>Consumer dispatch concurrency. Default 1.</summary>
    public RabbitBuilder ConsumerDispatchConcurrency(ushort count) { _consumerDispatchConcurrency = count.ToString(); return this; }
    /// <summary>Consumer dispatch concurrency from an expression.</summary>
    public RabbitBuilder ConsumerDispatchConcurrency(IExpression count) { _consumerDispatchConcurrency = count.ToTemplateString(); return this; }

    // ── SSL ───────────────────────────────────────────────────────────

    /// <summary>Enable SSL with optional server name and client certificate.</summary>
    public RabbitBuilder Ssl(IExpression? serverName = null, IExpression? certPath = null, IExpression? certPassphrase = null)
    {
        _ssl = true; _sslServerName = serverName?.ToTemplateString(); _sslCertPath = certPath?.ToTemplateString(); _sslCertPassword = certPassphrase?.ToTemplateString();
        return this;
    }

    /// <summary>PEM file with the root certificates the broker certificate must chain to, instead of the system trust store.</summary>
    public RabbitBuilder SslCaCertPath(IExpression path) { _sslCaCertPath = path.ToTemplateString(); return this; }

    /// <summary>Allowed TLS versions: <c>Tls12</c>, <c>Tls13</c> or both. Unset, the operating system chooses.</summary>
    public RabbitBuilder SslProtocols(System.Security.Authentication.SslProtocols protocols) { _sslProtocols = protocols; return this; }

    /// <summary>Revocation check of the broker certificate; <paramref name="softFail"/> accepts an undeterminable status.</summary>
    public RabbitBuilder RevocationMode(System.Security.Cryptography.X509Certificates.X509RevocationMode mode, bool softFail = false)
    {
        _revocationMode = mode; _revocationSoftFail = softFail;
        return this;
    }

    /// <summary>Log in with the TLS client certificate (<see cref="RabbitMQAuthMechanism.External"/>) instead of a password.</summary>
    public RabbitBuilder AuthMechanism(RabbitMQAuthMechanism mechanism) { _authMechanism = mechanism; return this; }

    // ── Build ─────────────────────────────────────────────────────────

    /// <summary>Builds the RabbitMQ endpoint URI string.</summary>
    public string Build()
    {
        var sb = new StringBuilder();
        sb.Append("rabbitmq:");
        sb.Append(_queue);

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

        // Connection
        AppendIf("host", _host);
        AppendIf("port", _port);
        AppendIf("username", _username);
        AppendIf("password", _password);
        AppendIf("virtualHost", _virtualHost);
        AppendIf("connectionFactory", _connectionFactory);
        AppendIf("clientName", _clientName);

        // Exchange
        AppendIf("exchange", _exchange);
        AppendIf("exchangeType", _exchangeType);
        AppendBoolExplicit("exchangeDurable", _exchangeDurable);
        AppendBoolExplicit("exchangeAutoDelete", _exchangeAutoDelete);
        AppendBool("declare", _declare);

        // Queue
        AppendBoolExplicit("durable", _durable);
        AppendBool("autoDelete", _autoDelete);
        AppendBool("exclusive", _exclusive);
        AppendIf("routingKey", _routingKey);

        // Message
        AppendIf("contentType", _contentType);
        AppendIf("messageTtl", _messageTtl);
        AppendIf("expires", _expires);

        // Consumer
        AppendIf("concurrentConsumers", _concurrentConsumers);
        AppendIf("prefetchCount", _prefetchCount);
        AppendIf("ackMode", _ackMode?.ToString().ToLowerInvariant());
        AppendIf("maximumRetryAttempts", _maximumRetryAttempts?.ToString());
        AppendIf("retryDelay", _retryDelay?.ToString());
        AppendBoolExplicit("rejectAndDontRequeue", _rejectAndDontRequeue);
        AppendBool("disableReplyTo", _disableReplyTo);
        AppendBool("batching", _batching);
        AppendIf("maxBatchMessages", _maxBatchMessages?.ToString());
        AppendIf("pollTimeoutMs", _pollTimeoutMs?.ToString());
        AppendIf("batchingIntervalMs", _batchingIntervalMs?.ToString());
        if (_transacted is { } transacted) Append("transacted", transacted ? "true" : "false");
        AppendBoolExplicit("mandatory", _mandatory);
        AppendBool("replyTo", _replyTo);
        AppendBool("preserveMessageQos", _preserveMessageQos);
        AppendBool("publisherConnection", _publisherConnection);
        AppendIf("timeout", _timeout);
        AppendIf("confirmTimeout", _confirmTimeout);

        // Queue limits
        AppendIf("maxLength", _maxLength);
        AppendIf("maxLengthBytes", _maxLengthBytes);
        AppendIf("overflow", _overflow);
        AppendIf("deadLetterExchange", _deadLetterExchange);
        AppendIf("deadLetterRoutingKey", _deadLetterRoutingKey);
        AppendIf("queueType", _queueType);
        AppendIf("maxPriority", _maxPriority);

        // Connection settings
        AppendBoolExplicit("automaticRecovery", _automaticRecovery);
        AppendBoolExplicit("topologyRecoveryEnabled", _topologyRecoveryEnabled);
        AppendIf("recoveryInterval", _recoveryInterval);
        AppendIf("heartbeat", _heartbeat);
        AppendIf("connectionTimeout", _connectionTimeout);
        AppendIf("socketReadTimeout", _socketReadTimeout);
        AppendIf("socketWriteTimeout", _socketWriteTimeout);
        AppendIf("continuationTimeout", _continuationTimeout);
        AppendIf("consumerDispatchConcurrency", _consumerDispatchConcurrency);

        // SSL
        AppendBool("ssl", _ssl);
        AppendIf("sslServerName", _sslServerName);
        AppendIf("sslCertPath", _sslCertPath);
        AppendIf("sslCertPassword", _sslCertPassword);
        AppendIf("sslCaCertPath", _sslCaCertPath);
        if (_sslProtocols != System.Security.Authentication.SslProtocols.None) Append("sslProtocols", _sslProtocols.ToString().Replace(" ", string.Empty));
        if (_revocationMode != System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck) Append("revocationMode", _revocationMode.ToString());
        AppendBool("revocationSoftFail", _revocationSoftFail);
        if (_authMechanism != RabbitMQAuthMechanism.Plain) Append("authMechanism", _authMechanism.ToString());

        return sb.ToString();
    }

    /// <summary>Implicit conversion to URI string.</summary>
    public static implicit operator string(RabbitBuilder b) => b.Build();

    /// <inheritdoc/>
    public override string ToString() => Build();
}
