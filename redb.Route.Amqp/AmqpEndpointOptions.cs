using redb.Route.Abstractions;
using redb.Route.Batching;
using redb.Route.Core;
using AmqpSymbol = global::Amqp.Types.Symbol;

namespace redb.Route.Amqp;

/// <summary>
/// Endpoint options for AMQP 1.0 transport. All properties are auto-bound from URI query parameters.
/// <para>
/// URI format: <c>amqp://address?host=broker&amp;port=5672&amp;user=admin&amp;password=admin&amp;...</c>
/// </para>
/// <para>
/// Supports: ActiveMQ Artemis, ActiveMQ Classic, Azure Service Bus, Amazon MQ, Qpid, any AMQP 1.0 broker.
/// </para>
/// </summary>
public sealed class AmqpEndpointOptions : EndpointOptions
{
    // ── Connection (override per-endpoint, fallback to component-level factory) ──

    /// <summary>Named connection factory from registry. Takes priority over inline params.</summary>
    [RegistryReference(typeof(AmqpConnectionFactory))]
    public string? ConnectionFactory { get; set; }

    /// <summary>
    /// Broker host (default: localhost). In a comma-separated list the connection opens to the first host; the others
    /// are not tried.
    /// </summary>
    public string Host { get; set; } = "localhost";

    /// <summary>
    /// A registry reference (<c>#name</c>) to an <see cref="redb.Route.Abstractions.IHeaderFilterStrategy"/> that
    /// decides which headers this endpoint carries between the exchange and AMQP application-properties (a request,
    /// a consumed message, a reply both ways), in place of <see cref="AmqpHeaderFilterStrategy"/>.
    /// </summary>
    [RegistryReference(typeof(IHeaderFilterStrategy))]
    public string? HeaderFilterStrategy { get; set; }

    /// <summary>Broker port. (default: 5672)</summary>
    public int Port { get; set; } = 5672;

    /// <summary>SASL username.</summary>
    public string? User { get; set; }

    /// <summary>SASL password.</summary>
    [Sensitive]
    public string? Password { get; set; }

    /// <summary>Container ID for this connection.</summary>
    public string? ContainerId { get; set; }

    /// <summary>Virtual host / AMQP hostname.</summary>
    public string? VirtualHost { get; set; }

    /// <summary>Enable SSL/TLS.</summary>
    public bool Ssl { get; set; }

    // ── AMQP terminus (Source/Target) ──

    /// <summary>
    /// Terminus durability: 0 = none, 1 = configuration, 2 = unsettled-state.
    /// Maps to <c>Source.Durable</c> / <c>Target.Durable</c>. (default: 0)
    /// </summary>
    public uint Durable { get; set; }

    /// <summary>
    /// Expiry policy for the terminus: link-detach, session-end, connection-close, never. (default: session-end)
    /// </summary>
    public string ExpiryPolicy { get; set; } = "session-end";

    /// <summary>Terminus timeout in seconds. (default: 0)</summary>
    public uint TerminusTimeout { get; set; }

    /// <summary>Distribution mode for the source: move or copy. (default: move)</summary>
    public string? DistributionMode { get; set; }

    /// <summary>Create dynamic terminus (broker assigns name). (default: false)</summary>
    public bool Dynamic { get; set; }

    /// <summary>
    /// JMS/AMQP selector filter expression. Applied as a Source filter.
    /// Example: <c>color='red' AND weight &gt; 10</c>
    /// </summary>
    public string? FilterSelector { get; set; }

    /// <summary>
    /// Terminus capabilities. Comma-separated AMQP symbols.
    /// Examples: <c>topic</c>, <c>queue</c>, <c>shared</c>, <c>global</c>.
    /// Artemis uses these to distinguish address types.
    /// </summary>
    public string? Capabilities { get; set; }

    // ── Link settlement ──

    /// <summary>
    /// Sender settle mode: Unsettled (0), Settled (1), Mixed (2). (default: Mixed)
    /// Controls at-most-once vs at-least-once delivery for producers.
    /// </summary>
    public int SenderSettleMode { get; set; } = 2;

    /// <summary>
    /// Receiver settle mode: First (0 = auto-ack), Second (1 = explicit ack). (default: First)
    /// </summary>
    public int ReceiverSettleMode { get; set; }

    // ── Consumer ──

    /// <summary>Link credit (prefetch). How many messages the broker can send before ack. (default: 100)</summary>
    public int Credit { get; set; } = 100;

    /// <summary>
    /// When a delivery is settled (<see cref="Core.AckMode"/>). <c>Manual</c> (default): accepted after a turn that ended
    /// well, released for redelivery on failure (at-least-once). <c>Auto</c>: accepted on receipt, before the route runs
    /// (at-most-once).
    /// </summary>
    public AckMode AckMode { get; set; } = AckMode.Manual;

    /// <inheritdoc />
    protected override string? UnknownParameterHint(string name)
        => name.Equals("autoAccept", StringComparison.OrdinalIgnoreCase)
            ? "'autoAccept' is replaced by 'ackMode': ackMode=manual (the default) accepts after the route, as autoAccept=true did; " +
              "ackMode=auto accepts on receipt. autoAccept=false left every delivery unsettled, with nothing to settle it."
            : null;

    /// <summary>Concurrent consumer workers: a number or "auto" (= max(CPU, 2)). Default 1 (serial, ordering preserved).</summary>
    // A string so "auto" binds verbatim instead of silently degrading to the int default (В-7).
    public string? ConcurrentConsumers { get; set; }

    /// <summary>Resolved consumer parallelism (see <see cref="ConcurrencyOption"/>).</summary>
    public int ResolvedConcurrentConsumers => ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers");

    /// <summary>Consumer receive timeout in seconds. 0 = infinite wait. (default: 60)</summary>
    public int ReceiveTimeout { get; set; } = 60;

    /// <summary>
    /// The consumer ignores a delivery's reply-to (Apache Camel <c>disableReplyTo</c>): the exchange is InOnly and no reply
    /// is sent. In batch mode such a delivery then goes into the batch instead of being rejected.
    /// </summary>
    public bool DisableReplyTo { get; set; }

    // ── Batch mode ──

    /// <summary>
    /// Batch mode (Apache Camel <c>batching</c>): the route gets one InOnly exchange whose body is a
    /// <c>List&lt;IMessage&gt;</c> of up to <see cref="MaxBatchMessages"/> deliveries of one receiver link, settled once
    /// after the route: accepted on success, released for redelivery on failure, as a single delivery is.
    /// </summary>
    public bool Batching { get; set; }

    /// <summary>Largest number of deliveries in a batch (default <see cref="Credit"/>). At most <see cref="Credit"/>.</summary>
    public int? MaxBatchMessages { get; set; }

    /// <summary>
    /// Batch mode: a batch with deliveries is sent on once no delivery came for this many milliseconds, restarted by
    /// every delivery (default 1000).
    /// </summary>
    public int PollTimeoutMs { get; set; } = 1000;

    /// <summary>Batch mode: a batch is sent on once this many milliseconds have passed since its first delivery.</summary>
    public int? BatchingIntervalMs { get; set; }

    /// <summary>The batch options, or <c>null</c> outside batch mode. Set by <see cref="ResolveBatch"/>.</summary>
    internal BatchOptions? Batch { get; private set; }

    /// <summary>
    /// Resolves the batch options. Fails, naming the endpoint, where batch mode cannot work: a batch option without
    /// <c>batching=true</c>, a value out of range, a batch larger than <see cref="Credit"/> (the broker sends no more
    /// unsettled deliveries than the link's credit), and an endpoint configured for request-reply (a batch is InOnly).
    /// </summary>
    internal void ResolveBatch(string endpoint)
    {
        Batch = BatchOptions.Resolve(endpoint, Batching, MaxBatchMessages, PollTimeoutMs, BatchingIntervalMs, Credit);
        if (Batch is null)
            return;
        if (Batch.MaxMessages > Credit)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': maxBatchMessages={Batch.MaxMessages} is larger than credit={Credit}; the broker " +
                "never sends more unsettled deliveries than the link's credit, so such a batch would only ever close by its " +
                "timeout. Raise credit, or lower maxBatchMessages.");
        if (ReplyTo)
            throw new InvalidOperationException(
                $"Endpoint '{endpoint}': batching=true cannot be combined with replyTo=true: a batch is one-way (InOnly) " +
                "and nobody would answer a request in it.");
    }

    // ── Producer: message defaults ──

    /// <summary>Set AMQP header.durable on outgoing messages. (default: true)</summary>
    public bool MessageDurable { get; set; } = true;

    /// <summary>Default message priority (0–9). (default: 4)</summary>
    public byte MessagePriority { get; set; } = 4;

    /// <summary>Message priority as expression (e.g. <c>${body['priority']}</c>). Resolved at runtime, overrides <see cref="MessagePriority"/> if set.</summary>
    public string? MessagePriorityExpression { get; set; }

    /// <summary>Default message TTL in milliseconds. 0 = no expiry.</summary>
    public uint MessageTtl { get; set; }

    /// <summary>Message TTL as expression (e.g. <c>${body['ttl']}</c>). Resolved at runtime, overrides <see cref="MessageTtl"/> if set.</summary>
    public string? MessageTtlExpression { get; set; }

    /// <summary>Default content-type for outgoing messages. (default: text/plain)</summary>
    public string ContentType { get; set; } = "text/plain";

    /// <summary>AMQP subject/routing property on outgoing messages.</summary>
    public string? Subject { get; set; }

    /// <summary>AMQP group-id for message grouping.</summary>
    public string? GroupId { get; set; }

    /// <summary>Enable request/reply pattern (creates temp reply-to address). (default: false)</summary>
    public bool ReplyTo { get; set; }

    /// <summary>
    /// Apache Camel <c>preserveMessageQos</c>: an ordinary (not request-reply) send keeps the <c>ReplyTo</c> and
    /// <c>ReplyToGroupId</c> headers as the message's reply-to. Off by default, as in Camel's JMS: a message consumed with a
    /// sender's reply-to and forwarded to this endpoint does not carry that reply-to on, so no consumer answers into an
    /// address of another system. The correlation id is always carried.
    /// </summary>
    public bool PreserveMessageQos { get; set; }

    /// <summary>
    /// Request/reply timeout in seconds; with <see cref="LocalTransactions"/> it also bounds each step of a transaction
    /// (declare, every send, discharge). (default: 30)
    /// </summary>
    public int Timeout { get; set; } = 30;

    /// <summary>
    /// Send-side timeout (seconds) for the consumer's RPC reply <c>SenderLink.SendAsync</c>.
    /// Kept short on purpose: if the originating client has gone away its reply address is
    /// dead, and a long send timeout would block the consumer slot. (default: 2)
    /// </summary>
    public int ReplyTimeout { get; set; } = 2;

    // ── Transacted ──

    /// <summary>
    /// Producer: whether the send joins the enclosing <c>.Transacted()</c> block. Unset, it follows the block: deferred
    /// until the database commits inside one, sent at once outside. <c>true</c> requires a block and fails outside one;
    /// <c>false</c> sends at once even inside one, outside the block's transaction. A request-reply producer
    /// (<see cref="ReplyTo"/>) always sends at once and refuses <c>true</c>.
    /// </summary>
    public bool? Transacted { get; set; }

    /// <summary>
    /// Producer: the sends it defers in a <c>.Transacted()</c> block commit in one AMQP local transaction when the block
    /// commits — a coordinator link declares it, the sends carry it, one discharge commits it — so they arrive together
    /// or not at all; a rejected send, or any failure before the discharge, discharges it as failed. The broker must
    /// support AMQP local transactions (ActiveMQ Artemis, Qpid, Azure Service Bus; not RabbitMQ's AMQP 1.0 plugin): one
    /// that refuses the coordinator fails the commit. Unset, the deferred sends go out one after the other.
    /// </summary>
    public bool LocalTransactions { get; set; }

    // ── Topology ──

    /// <summary>
    /// Declare the address on the broker if it doesn't exist. Requires broker support.
    /// Artemis auto-creates by default. (default: false)
    /// </summary>
    public bool Declare { get; set; }

    /// <summary>
    /// Routing type for Artemis: ANYCAST (queue semantics) or MULTICAST (topic semantics).
    /// Mapped to capabilities. (default: ANYCAST)
    /// </summary>
    public string RoutingType { get; set; } = "ANYCAST";

    /// <inheritdoc />
    public override void Validate()
    {
        if (Port is < 1 or > 65535)
            throw new ArgumentException($"AMQP port must be 1–65535, got: {Port}");

        if (Credit < 0)
            throw new ArgumentException($"AMQP credit (prefetch) must be >= 0, got: {Credit}");

        _ = ConcurrencyOption.Resolve(ConcurrentConsumers, "concurrentConsumers"); // loud on garbage

        if (SenderSettleMode is < 0 or > 2)
            throw new ArgumentException($"SenderSettleMode must be 0–2, got: {SenderSettleMode}");

        if (ReceiverSettleMode is < 0 or > 1)
            throw new ArgumentException($"ReceiverSettleMode must be 0–1, got: {ReceiverSettleMode}");

        if (Durable > 2)
            throw new ArgumentException($"Durable must be 0–2, got: {Durable}");

        // A typo must fail at endpoint creation, not silently at terminus build time.
        ResolveExpiryPolicy();

        if (LocalTransactions && ReplyTo)
            throw new ArgumentException(
                "'localTransactions' commits deferred sends, and a request-reply producer (replyTo=true) never defers " +
                "one: its request has to leave at once for the reply to come. Drop one of the two.");
        if (LocalTransactions && Transacted == false)
            throw new ArgumentException(
                "'localTransactions' commits the sends deferred in a .Transacted() block, and 'transacted=false' sends at " +
                "once, deferring none. Drop one of the two.");
    }

    /// <summary>
    /// Resolves the terminus capabilities as an array of AMQP symbols.
    /// Combines explicit Capabilities with RoutingType for Artemis compatibility.
    /// </summary>
    internal string[] ResolveCapabilities()
    {
        var caps = new List<string>();

        if (!string.IsNullOrEmpty(Capabilities))
        {
            caps.AddRange(Capabilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        // Artemis routing type as capability
        if (!string.IsNullOrEmpty(RoutingType))
        {
            var rt = RoutingType.ToUpperInvariant() switch
            {
                "ANYCAST" => "queue",
                "MULTICAST" => "topic",
                _ => RoutingType.ToLowerInvariant()
            };

            if (!caps.Contains(rt, StringComparer.OrdinalIgnoreCase))
                caps.Add(rt);
        }

        return caps.ToArray();
    }

    /// <summary>
    /// Maps the ExpiryPolicy string to the AMQP symbol value. A typo throws instead of silently
    /// becoming session-end — on a durable subscription that silent fallback meant the broker
    /// dropped the subscription between restarts (принцип A1 свипа; ревью дуги, M12).
    /// </summary>
    internal AmqpSymbol ResolveExpiryPolicy()
    {
        return ExpiryPolicy.ToLowerInvariant() switch
        {
            "link-detach" => new AmqpSymbol("link-detach"),
            "session-end" => new AmqpSymbol("session-end"),
            "connection-close" => new AmqpSymbol("connection-close"),
            "never" => new AmqpSymbol("never"),
            _ => throw new ArgumentException(
                $"Invalid value '{ExpiryPolicy}' for option 'expiryPolicy'. " +
                "Valid values: link-detach, session-end, connection-close, never.")
        };
    }
}
