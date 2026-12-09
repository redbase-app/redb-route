using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Extensions;

namespace redb.Route.RabbitMQ;

/// <summary>
/// RabbitMQ endpoint. The queue name comes from <see cref="EndpointUri.Path"/>.
/// Manages connection and channel lifecycle for a single URI.
/// Supports publisher confirms, automatic recovery, and transacted channels.
/// </summary>
public sealed class RabbitMQEndpoint : EndpointBase<RabbitMQEndpointOptions>
{
    private readonly RabbitMQComponent _component;
    private readonly List<IChannel> _channels = new();

    /// <summary>The connections this endpoint publishes over; its health follows the broker's blocking of them.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IConnection, byte> _publishConnections = new();

    /// <summary>
    /// <see cref="EndpointHealthStatus.Critical"/> while the broker blocks a connection this endpoint publishes over
    /// (a memory or disk alarm): its sends wait for a confirm that does not come and fail after <c>confirmTimeout</c>.
    /// The endpoint returns to its computed status when the broker unblocks the connection.
    /// </summary>
    protected override (EndpointHealthStatus Status, string Reason)? TransportCondition
    {
        get
        {
            foreach (var connection in _publishConnections.Keys)
            {
                if (_component.BlockedReason(connection) is { } reason)
                    return (EndpointHealthStatus.Critical, $"The broker blocks publishing on this endpoint's connection: {reason}");
            }
            return null;
        }
    }

    /// <summary>Queue name from the URI path (may be empty for auto-generated queues).</summary>
    public string QueueName { get; }

    /// <summary>Logger from the parent component.</summary>
    internal ILogger? Logger { get; }

    /// <summary>Typed options (exposed for consumer/producer).</summary>
    internal RabbitMQEndpointOptions EndpointOptions => Options;

    /// <summary>
    /// Whether the client brings a consumer back by itself after a lost connection: automatic recovery with topology
    /// recovery, from the endpoint's options or from the registry connection factory it names. Otherwise the consumer
    /// resubscribes on its own.
    /// </summary>
    internal bool ClientRestoresConsumers
    {
        get
        {
            if (Options.ConnectionFactory is { } name
                && _component.Context.GetRequiredFromRegistry<RabbitMQConnectionFactory>(name) is { } factory)
                return factory.AutomaticRecovery && factory.TopologyRecoveryEnabled;
            return Options.AutomaticRecovery && Options.TopologyRecoveryEnabled;
        }
    }

    /// <summary>The pooled connection a channel of this use runs over (the same one <see cref="CreateChannelAsync"/> takes).</summary>
    internal Task<IConnection> GetConnectionAsync(RabbitMQConnectionUse use, CancellationToken ct)
        => _component.GetOrCreateConnectionAsync(this, use, ct);

    /// <summary>Creates a RabbitMQ endpoint.</summary>
    public RabbitMQEndpoint(EndpointUri uri, RabbitMQComponent component, RabbitMQEndpointOptions options)
        : base(uri, component, options)
    {
        _component = component ?? throw new ArgumentNullException(nameof(component));
        QueueName = uri.Path;
        Logger = component.Logger;

        // Default exchange routes by queue name — if RoutingKey is not explicitly set,
        // use QueueName so publish is routed correctly.
        if (string.IsNullOrEmpty(options.Exchange) && string.IsNullOrEmpty(options.RoutingKey)
            && !string.IsNullOrEmpty(QueueName))
        {
            options.RoutingKey = QueueName;
        }

        _headerFilter = new EndpointHeaderFilter(this, options.HeaderFilterStrategy);
    }

    private readonly EndpointHeaderFilter _headerFilter;

    /// <summary>
    /// The header filter strategy of this endpoint: the one <c>headerFilterStrategy=#name</c> names, or
    /// <see cref="RabbitMQHeaderFilterStrategy.Default"/>. A name the registry does not hold fails when the producer or
    /// consumer is built.
    /// </summary>
    internal IHeaderFilterStrategy HeaderFilterStrategy => _headerFilter.Or(RabbitMQHeaderFilterStrategy.Default);

    /// <inheritdoc />
    public override IProducer CreateProducer() => new RabbitMQProducer(this, Options);

    /// <inheritdoc />
    public override IConsumer CreateConsumer(IProcessor processor) => new RabbitMQConsumer(this, processor, Options);

    /// <summary>
    /// Creates a new channel on the shared connection. Thread-safe.
    /// Each producer/consumer MUST get its own channel to avoid deadlocks
    /// (e.g. consumer processing a message that publishes on the same channel blocks confirms).
    /// Publisher confirms are enabled by default but must be disabled for transacted channels
    /// (RabbitMQ does not allow confirm + tx mode on the same channel).
    /// </summary>
    /// <param name="use">What the channel is for: with <c>publisherConnection=true</c> publishing goes over a connection of its own.</param>
    /// <param name="publisherConfirms">Enable publisher confirms (default true). Set to false for transacted channels.</param>
    /// <param name="consumerDispatchConcurrency">
    /// Per-channel consumer dispatch concurrency. When <c>null</c> the channel inherits the value from the
    /// connection (<see cref="ConnectionFactory.ConsumerDispatchConcurrency"/>).
    /// <para>
    /// CRITICAL: the <see cref="CreateChannelOptions"/> constructor parameter defaults to
    /// <see cref="Constants.DefaultConsumerDispatchConcurrency"/> (= 1), NOT <c>null</c> — so omitting it
    /// pins every channel to serial dispatch and silently overrides the connection-level setting. We
    /// therefore always pass this value explicitly (null = inherit, N = override).
    /// </para>
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    internal async Task<IChannel> CreateChannelAsync(
        RabbitMQConnectionUse use,
        bool publisherConfirms = true,
        ushort? consumerDispatchConcurrency = null,
        CancellationToken ct = default)
    {
        var connection = await _component.GetOrCreateConnectionAsync(this, use, ct).ConfigureAwait(false);
        if (use == RabbitMQConnectionUse.Publish)
        {
            foreach (var closed in _publishConnections.Keys.Where(c => !c.IsOpen))
                _publishConnections.TryRemove(closed, out _);
            _publishConnections.TryAdd(connection, 0);
        }

        // For confirm-tracking channels we MUST supply an explicit ThrottlingRateLimiter sized
        // to MaxOutstandingConfirms. RabbitMQ.Client 7.x defaults to a tiny built-in limiter
        // that surfaces as "Could not acquire a lease from the rate limiter" under publish bursts.
        //
        // We ALSO pass consumerDispatchConcurrency explicitly (even null) because the ctor's 4th
        // parameter defaults to 1, not null — omitting it clamps the channel to serial dispatch and
        // clobbers whatever the connection/ConnectionFactory set. Passing null restores "inherit".
        var channelOpts = publisherConfirms
            ? new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true,
                outstandingPublisherConfirmationsRateLimiter: new ThrottlingRateLimiter(
                    Options.MaxOutstandingConfirms > 0 ? Options.MaxOutstandingConfirms : 2048),
                consumerDispatchConcurrency: consumerDispatchConcurrency)
            : new CreateChannelOptions(
                publisherConfirmationsEnabled: false,
                publisherConfirmationTrackingEnabled: false,
                outstandingPublisherConfirmationsRateLimiter: null,
                consumerDispatchConcurrency: consumerDispatchConcurrency);

        var channel = await connection.CreateChannelAsync(channelOpts, ct).ConfigureAwait(false);

        AttachChannelLifecycleHandlers(channel);

        lock (_channels) { _channels.Add(channel); }

        Logger?.LogDebug("RabbitMQ channel created (confirms={Confirms})", publisherConfirms);
        return channel;
    }

    /// <summary>Number of channels currently tracked by this endpoint (open or not). For diagnostics and tests.</summary>
    internal int TrackedChannelCount { get { lock (_channels) { return _channels.Count; } } }

    /// <summary>
    /// Unregisters a channel from the endpoint's tracking list and closes+disposes it.
    /// <para>
    /// The owner of a channel (a consumer or producer) must call this when it stops, so the channel is
    /// released on a per-route Stop/Start cycle — <see cref="Stop"/> is only invoked on full context
    /// teardown, so relying on it leaks one channel per Stop/Start of an individual route.
    /// </para>
    /// Safe to call more than once for the same channel: <see cref="Stop"/> guards on <see cref="IChannel.IsOpen"/>,
    /// and removal from the list is idempotent.
    /// </summary>
    internal async Task ReleaseChannelAsync(IChannel? channel, CancellationToken ct = default)
    {
        if (channel is null) return;

        lock (_channels) { _channels.Remove(channel); }

        if (channel.IsOpen)
        {
            try { await channel.CloseAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) { Logger?.LogWarning(ex, "Error closing RabbitMQ channel"); }
        }
        try { channel.Dispose(); }
        catch (Exception ex) { Logger?.LogDebug(ex, "Error disposing RabbitMQ channel"); }
    }

    /// <summary>
    /// Subscribes diagnostic logging to channel-level events. Without these handlers,
    /// failures like "message not routed" (BasicReturn), broker-side channel shutdown,
    /// and callback exceptions are silently swallowed by the .NET client.
    /// </summary>
    /// <summary>
    /// A returned reply whose client is gone: <c>amq.gen-*</c> is an auto-generated exclusive reply queue, and
    /// <c>amq.rabbitmq.reply-to.*</c> the direct reply-to pseudo-queue. Once the client timed out, its reply address
    /// is gone and a late reply comes back — normal, not a problem worth a Warning.
    /// </summary>
    internal static bool IsTransientReplyTo(string? routingKey)
        => !string.IsNullOrEmpty(routingKey)
           && (routingKey.StartsWith("amq.gen-", StringComparison.Ordinal)
               || routingKey.StartsWith("amq.rabbitmq.reply-to", StringComparison.Ordinal));

    private void AttachChannelLifecycleHandlers(IChannel channel)
    {
        channel.ChannelShutdownAsync += (sender, args) =>
        {
            if (args.Initiator == ShutdownInitiator.Application)
            {
                Logger?.LogDebug("RabbitMQ channel shutdown by application: {Reason}", args.ReplyText);
            }
            else
            {
                Logger?.LogWarning(
                    "RabbitMQ channel shutdown unexpectedly: initiator={Initiator}, code={Code}, reason={Reason}",
                    args.Initiator, args.ReplyCode, args.ReplyText);
            }
            return Task.CompletedTask;
        };

        channel.CallbackExceptionAsync += (sender, args) =>
        {
            Logger?.LogError(args.Exception, "RabbitMQ channel callback exception in {Detail}", args.Detail);
            return Task.CompletedTask;
        };

        channel.BasicReturnAsync += (sender, args) =>
        {
            if (IsTransientReplyTo(args.RoutingKey))
            {
                Logger?.LogDebug(
                    "RabbitMQ BasicReturn (transient reply-to): routingKey={RoutingKey}, code={Code}, reason={Reason}",
                    args.RoutingKey, args.ReplyCode, args.ReplyText);
            }
            else
            {
                Logger?.LogWarning(
                    "RabbitMQ BasicReturn: exchange={Exchange}, routingKey={RoutingKey}, code={Code}, reason={Reason}, bodySize={Size} — message NOT routed",
                    args.Exchange, args.RoutingKey, args.ReplyCode, args.ReplyText, args.Body.Length);
            }
            return Task.CompletedTask;
        };

        channel.BasicNacksAsync += (sender, args) =>
        {
            Logger?.LogWarning(
                "RabbitMQ BasicNack from broker: deliveryTag={Tag}, multiple={Multiple} — publish was rejected",
                args.DeliveryTag, args.Multiple);
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Subscribes diagnostic logging to connection-level events. Invoked by
    /// <see cref="RabbitMQComponent"/> exactly once per pooled connection.
    /// </summary>
    internal void AttachConnectionLifecycleHandlers(IConnection connection)
    {
        connection.ConnectionShutdownAsync += (sender, args) =>
        {
            if (args.Initiator == ShutdownInitiator.Application)
            {
                Logger?.LogInformation("RabbitMQ connection shutdown by application: {Reason}", args.ReplyText);
            }
            else
            {
                Logger?.LogWarning(
                    "RabbitMQ connection shutdown unexpectedly: initiator={Initiator}, code={Code}, reason={Reason}",
                    args.Initiator, args.ReplyCode, args.ReplyText);
            }
            return Task.CompletedTask;
        };

        connection.RecoverySucceededAsync += (sender, args) =>
        {
            // The host the pooled connection recovered to, not this endpoint's URI host (a connection factory may name another).
            Logger?.LogInformation("RabbitMQ connection recovery SUCCEEDED: host={Host}:{Port}", connection.Endpoint.HostName, connection.Endpoint.Port);
            return Task.CompletedTask;
        };

        connection.ConnectionBlockedAsync += (sender, args) =>
        {
            Logger?.LogWarning("RabbitMQ connection BLOCKED by broker: reason={Reason} — publish paused", args.Reason);
            return Task.CompletedTask;
        };

        connection.ConnectionUnblockedAsync += (sender, args) =>
        {
            Logger?.LogInformation("RabbitMQ connection UNBLOCKED — publish resumed");
            return Task.CompletedTask;
        };

        connection.CallbackExceptionAsync += (sender, args) =>
        {
            Logger?.LogError(args.Exception, "RabbitMQ connection callback exception in {Detail}", args.Detail);
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Declares exchange, queue, and bindings according to endpoint options.
    /// </summary>
    /// <summary>
    /// Declares the exchange, the queue and its binding when <c>declare=true</c>. An empty queue name is a temporary
    /// queue that only a consumer has: the broker names it, it is bound and returned, and the consumer reads that
    /// name. A producer with an empty queue name declares the exchange only, a queue of its own would take copies of
    /// what it publishes and nobody would read them.
    /// </summary>
    /// <returns>The name of the declared queue, or <c>null</c> when no queue was declared.</returns>
    internal async Task<string?> DeclareTopologyAsync(IChannel channel, RabbitMQConnectionUse use, CancellationToken ct = default)
    {
        if (!Options.Declare) return null;

        var exchangeName = Options.Exchange;
        var queueName = QueueName;
        var routingKey = Options.RoutingKey;

        // 1. Declare exchange if named
        if (!string.IsNullOrEmpty(exchangeName))
        {
            await channel.ExchangeDeclareAsync(
                exchange: exchangeName,
                type: Options.ExchangeType,
                durable: Options.ExchangeDurable,
                autoDelete: Options.ExchangeAutoDelete,
                arguments: null,
                cancellationToken: ct).ConfigureAwait(false);

            Logger?.LogDebug("RabbitMQ exchange declared: {Exchange} (type={Type})", exchangeName, Options.ExchangeType);
        }

        // 2. Declare queue
        var isTemporary = string.IsNullOrEmpty(queueName);
        if (isTemporary && use != RabbitMQConnectionUse.Consume)
            return null;

        var queueArgs = Options.BuildQueueArguments();

        var result = await channel.QueueDeclareAsync(
            queue: queueName,
            durable: !isTemporary && Options.Durable,
            exclusive: isTemporary || Options.Exclusive,
            autoDelete: isTemporary || Options.AutoDelete,
            arguments: queueArgs.Count > 0 ? queueArgs! : null,
            cancellationToken: ct).ConfigureAwait(false);

        Logger?.LogDebug("RabbitMQ queue declared: {Queue} (durable={Durable})", result.QueueName, Options.Durable);

        // 3. Bind queue to exchange
        if (!string.IsNullOrEmpty(exchangeName))
        {
            await channel.QueueBindAsync(
                queue: result.QueueName,
                exchange: exchangeName,
                routingKey: routingKey,
                arguments: null,
                cancellationToken: ct).ConfigureAwait(false);

            Logger?.LogDebug("RabbitMQ queue bound: {Queue} → {Exchange} (routingKey={RoutingKey})",
                result.QueueName, exchangeName, routingKey);
        }

        return result.QueueName;
    }

    /// <inheritdoc />
    public override async Task Stop(CancellationToken ct = default)
    {
        // Close channels owned by this endpoint. The pooled IConnection is owned by
        // RabbitMQComponent and is NOT closed here — it survives Stop/Start cycles and is
        // released only on RouteContext.DisposeAsync (which calls Component.DisposeAsync).
        List<IChannel> channelsCopy;
        lock (_channels) { channelsCopy = new List<IChannel>(_channels); _channels.Clear(); }

        foreach (var ch in channelsCopy)
        {
            if (ch is { IsOpen: true })
            {
                try { await ch.CloseAsync(ct).ConfigureAwait(false); }
                catch (Exception ex) { Logger?.LogWarning(ex, "Error closing RabbitMQ channel"); }
            }
            try { ch.Dispose(); }
            catch (Exception ex) { Logger?.LogDebug(ex, "Error disposing RabbitMQ channel"); }
        }

        Logger?.LogInformation("RabbitMQ endpoint stopped: {Uri}", EndpointUri.ForLog(Uri.ToString(), Logger));
    }
}

/// <summary>What a channel is opened for, which decides its connection when <c>publisherConnection=true</c>.</summary>
internal enum RabbitMQConnectionUse
{
    /// <summary>Consuming and acknowledging.</summary>
    Consume,

    /// <summary>Publishing: producer sends, RPC requests with their reply queue, and a consumer's RPC replies.</summary>
    Publish,
}
