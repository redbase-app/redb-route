using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.MqttNet.Connection;
using redb.Route.Telemetry;

namespace redb.Route.MqttNet;

/// <summary>
/// MQTT consumer that subscribes to a topic and forwards messages to the route processor.
/// Uses MQTTnet's <see cref="IMqttClient"/> for the connection.
/// <para>
/// Every message is acknowledged by the consumer after the route, never by MQTTnet on receipt, in serial and concurrent
/// mode alike. MQTT has no negative acknowledgement: the broker sends an unacknowledged QoS 1 or QoS 2 message again
/// only when the client connects again to a session the broker kept, and it sends no more unacknowledged messages than
/// the receive window. A failed message is therefore acknowledged when the broker would never send it again (QoS 0, or
/// a session that ends with the connection), and on a kept session it is left unacknowledged and the consumer
/// disconnects and connects again after a backoff, so that the broker sends it again. This follows Apache Camel's
/// paho-mqtt5 consumer as corrected by CAMEL-25793; unlike Paho, MQTTnet holds back the PUBREC of a QoS 2 message until
/// the acknowledgement, so a QoS 2 message comes again as well.
/// </para>
/// </summary>
internal sealed class MqttConsumer : IConsumer
{
    /// <summary>The first pause before a reconnect after a failed message; it doubles per failed message in a row.</summary>
    internal const int MinReconnectDelayMs = 1000;

    private readonly MqttEndpoint _endpoint;
    public IEndpoint Endpoint => _endpoint;
    private readonly IProcessor _processor;
    private readonly MqttEndpointOptions _options;

    private IMqttClient? _client;
    private readonly InflightDrainGuard _drain = new();
    private ILogger? _logger;

    // Concurrent-dispatch pool (only when ConcurrentConsumers > 1). Received messages are handed to a
    // bounded channel + N workers; each message is settled only AFTER its worker finishes.
    private Channel<MqttDispatch>? _queue;
    private Task[]? _workers;

    // Reconnect after a failed message on a kept session. _connection counts the connections of the client: a message is
    // acknowledged only on the connection it arrived on, its packet id means nothing on a later one (the broker sends it
    // again there). _failedReconnects counts the failed messages in a row that made the consumer reconnect, for the
    // backoff; a success resets it. _reconnecting is 1 while a reconnect is scheduled or running.
    private int _connection;
    private int _failedReconnects;
    private int _reconnecting;
    private volatile bool _stopping;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;

    private readonly record struct MqttDispatch(IExchange Exchange, MqttApplicationMessageReceivedEventArgs Args, int Connection);

    /// <summary>Drain timeout for graceful stop (default 30s).</summary>
    internal TimeSpan DrainTimeout { get => _drain.DrainTimeout; set => _drain.DrainTimeout = value; }

    /// <summary>The failed messages in a row that made the consumer reconnect (for tests).</summary>
    internal int FailedReconnects => Volatile.Read(ref _failedReconnects);

    internal MqttConsumer(MqttEndpoint endpoint, IProcessor processor, MqttEndpointOptions options)
    {
        _endpoint = endpoint;
        _processor = processor;
        _options = options;
        _logger = (endpoint.Component as ComponentBase)?.Logger;
    }

    /// <inheritdoc/>
    public async Task Start(CancellationToken ct = default)
    {
        _drain.Start(ct);
        _stopping = false;
        Volatile.Write(ref _failedReconnects, 0);
        Volatile.Write(ref _reconnecting, 0);
        _reconnectCts = new CancellationTokenSource();

        try
        {
            var brokerOptions = ResolveBrokerOptions();
            var factory = _endpoint.MqttComponent.ClientFactory ?? new DefaultMqttClientFactory();

            _client = await factory.CreateConnectedClientAsync(brokerOptions, _options.ClientId, ct)
                .ConfigureAwait(false);

            await _client.SubscribeAsync(BuildSubscribeOptions(), ct).ConfigureAwait(false);

            // Concurrent dispatch: start N workers that process messages in parallel. Serial (default) processes inline
            // in the handler. Both settle each message after the route.
            if (_options.ResolvedConcurrentConsumers > 1)
            {
                _queue = Channel.CreateBounded<MqttDispatch>(new BoundedChannelOptions(_options.ResolvedConcurrentConsumers)
                {
                    FullMode = BoundedChannelFullMode.Wait, // backpressure: throttle the receive loop to pool capacity
                    SingleReader = false,
                    SingleWriter = true // MQTTnet invokes the received-handler serially on one client
                });
                _workers = new Task[_options.ResolvedConcurrentConsumers];
                for (var i = 0; i < _options.ResolvedConcurrentConsumers; i++)
                    _workers[i] = Task.Run(() => WorkerLoop(_drain.ProcessingToken));
            }

            // Attach handler AFTER subscribe to avoid receiving unrelated events on shared client
            _client.ApplicationMessageReceivedAsync += OnMessageReceived;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "MQTT consumer Start failed for topic {Topic}", GetEffectiveTopic());
            if (_client != null) { _client.Dispose(); _client = null; }
            _reconnectCts.Dispose();
            _reconnectCts = null;
            _drain.Dispose();
            throw;
        }

        _logger ??= (_endpoint.Component as ComponentBase)?.Logger;
        _logger?.LogInformation("MQTT consumer started: {Server}:{Port} topic={Topic}", _options.Server, _options.Port, GetEffectiveTopic());
    }

    /// <inheritdoc/>
    public async Task Stop(CancellationToken ct = default)
    {
        // A message that fails from here on is left as it is: no reconnect is started, a scheduled one is cancelled.
        _stopping = true;
        _reconnectCts?.Cancel();
        if (_reconnectTask is { } reconnect)
        {
            try { await reconnect.ConfigureAwait(false); }
            catch (Exception ex) { _logger?.LogDebug(ex, "MQTT: reconnect ended with an error during stop"); }
            _reconnectTask = null;
        }

        if (_client != null)
        {
            _client.ApplicationMessageReceivedAsync -= OnMessageReceived;

            // Concurrent mode: stop accepting new work; workers finish the queued backlog.
            _queue?.Writer.TryComplete();

            // Drain in-flight (waits for the inflight count to hit zero; force-cancels on timeout)
            await _drain.DrainAsync(ct, _logger, "mqtt").ConfigureAwait(false);

            if (_workers != null)
            {
                try { await Task.WhenAll(_workers).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                _workers = null;
            }

            if (_client.IsConnected)
            {
                // A kept session keeps its subscription, as in Camel: the unacknowledged messages of the session come
                // to the next start.
                if (!IsSessionKeptAfterDisconnect())
                {
                    try
                    {
                        await _client.UnsubscribeAsync(
                            new MqttClientUnsubscribeOptionsBuilder()
                                .WithTopicFilter(GetEffectiveTopic())
                                .Build(), ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) { _logger?.LogWarning(ex, "MQTT: error unsubscribing during stop"); }
                }

                try
                {
                    await _client.DisconnectAsync(
                        new MqttClientDisconnectOptionsBuilder()
                            .WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection)
                            .Build(), ct).ConfigureAwait(false);
                }
                catch (Exception ex) { _logger?.LogWarning(ex, "MQTT: error disconnecting during stop"); }
            }

            _client.Dispose();
            _client = null;
        }

        _reconnectCts?.Dispose();
        _reconnectCts = null;
        _drain.Dispose();
        _logger ??= (_endpoint.Component as ComponentBase)?.Logger;
        _logger?.LogInformation("MQTT consumer stopped: {Server}:{Port}", _options.Server, _options.Port);
    }

    private async Task OnMessageReceived(MqttApplicationMessageReceivedEventArgs args)
    {
        // The consumer settles every message itself, after the route; a message the stop leaves unprocessed is not
        // acknowledged either.
        args.AutoAcknowledge = false;

        if (_drain.ProcessingToken.IsCancellationRequested)
            return;

        var connection = Volatile.Read(ref _connection);
        var exchange = CreateExchange(args.ApplicationMessage);

        // Serial (default): process inline, one message at a time.
        if (_queue is null)
        {
            _drain.Increment(); // balanced by ProcessAndSettle's finally
            await ProcessAndSettle(exchange, args, connection, _drain.ProcessingToken).ConfigureAwait(false);
            return;
        }

        // Concurrent: hand off to a worker, which settles after the route, so a fast producer keeps the receive loop
        // moving while up to N messages process in parallel.
        _drain.Increment(); // balanced by ProcessAndSettle's finally (worker path or inline fallback)
        try
        {
            await _queue.Writer.WriteAsync(new MqttDispatch(exchange, args, connection), _drain.ProcessingToken).ConfigureAwait(false);
        }
        catch (Exception) // ChannelClosedException / cancellation during shutdown
        {
            // Could not enqueue — process inline so the message is not lost.
            await ProcessAndSettle(exchange, args, connection, _drain.ProcessingToken).ConfigureAwait(false);
        }
    }

    private async Task WorkerLoop(CancellationToken ct)
    {
        try
        {
            await foreach (var d in _queue!.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                await ProcessAndSettle(d.Exchange, d.Args, d.Connection, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }
    }

    private async Task ProcessAndSettle(IExchange exchange, MqttApplicationMessageReceivedEventArgs args, int connection,
        CancellationToken ct)
    {
        using var span = StartReceiveSpan(args.ApplicationMessage);
        try
        {
            Exception? failure = null;
            try
            {
                await _processor.Process(exchange, ct).ConfigureAwait(false);
                exchange.ThrowIfUnhandledFailure();
            }
            // Our own stop is not a failure, and the message is left unacknowledged; any other cancellation, a timeout
            // inside the route, is a failure.
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = ex;
                span.Activity.RecordFailure(ex);
            }

            if (failure is null)
            {
                if (await AcknowledgeAsync(args, connection).ConfigureAwait(false))
                    Volatile.Write(ref _failedReconnects, 0);
            }
            else
            {
                await SettleFailureAsync(args, connection, failure).ConfigureAwait(false);
            }
        }
        finally
        {
            _drain.Decrement();
            await exchange.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Settles a message the route failed on. When the broker would never send it again (QoS 0, or a session that ends
    /// with the connection) it is acknowledged, which frees its place in the receive window: holding it back would retry
    /// nothing and, repeated, stop the consumer. On a kept session it stays unacknowledged and the consumer reconnects,
    /// so that the broker sends it again.
    /// </summary>
    private async Task SettleFailureAsync(MqttApplicationMessageReceivedEventArgs args, int connection, Exception failure)
    {
        var message = args.ApplicationMessage;
        if (_stopping)
        {
            _logger?.LogError(failure,
                "MQTT message processing failed: topic={Topic}; not acknowledged, the consumer is stopping", message.Topic);
            return;
        }

        if (message.QualityOfServiceLevel == MqttQualityOfServiceLevel.AtMostOnce || !IsSessionKeptAfterDisconnect())
        {
            _logger?.LogError(failure,
                "MQTT message processing failed: topic={Topic}; acknowledged, the broker does not send it again " +
                "(QoS {Qos}, session not kept after disconnect: cleanSession=false and sessionExpiryInterval > 0 keep it)",
                message.Topic, (int)message.QualityOfServiceLevel);
            await AcknowledgeAsync(args, connection).ConfigureAwait(false);
            return;
        }

        _logger?.LogError(failure,
            "MQTT message processing failed: topic={Topic}; left unacknowledged, the consumer reconnects so that the " +
            "broker sends it again", message.Topic);
        ScheduleReconnect(connection);
    }

    /// <summary>
    /// Acknowledges a message on the connection it arrived on; returns whether it was. A message of an earlier connection
    /// is left: its packet id belongs to that connection, and the broker sends it again on the current one.
    /// </summary>
    private async Task<bool> AcknowledgeAsync(MqttApplicationMessageReceivedEventArgs args, int connection)
    {
        if (connection != Volatile.Read(ref _connection))
        {
            _logger?.LogDebug(
                "MQTT: message on topic {Topic} is not acknowledged: it arrived on a connection the consumer has closed " +
                "since, the broker sends it again", args.ApplicationMessage.Topic);
            return false;
        }

        try
        {
            await args.AcknowledgeAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "MQTT: acknowledge failed: topic={Topic}", args.ApplicationMessage.Topic);
            return false;
        }
    }

    /// <summary>
    /// Whether the broker keeps the session after the connection closes: no clean start, and under MQTT 5 a Session
    /// Expiry Interval above 0 (an absent interval is 0, 3.1.2.11.2). Read from the client's own options, so a custom
    /// <see cref="IMqttClientFactory"/> that speaks MQTT 3.1.1 counts by its clean-session flag alone.
    /// </summary>
    private bool IsSessionKeptAfterDisconnect()
    {
        var options = _client?.Options;
        if (options is null || options.CleanSession)
            return false;
        return options.ProtocolVersion != MqttProtocolVersion.V500 || options.SessionExpiryInterval > 0;
    }

    /// <summary>
    /// The pause before the reconnect for the given failed message in a row: 1 second, doubled for each further one, up
    /// to <paramref name="maxDelayMs"/>, but never below 1 second, so a message that always fails does not reconnect in
    /// a tight loop (Camel's <c>reconnectDelay</c>).
    /// </summary>
    internal static TimeSpan ReconnectDelay(int attempt, int maxDelayMs)
    {
        var delay = (long)MinReconnectDelayMs << Math.Min(Math.Max(attempt, 1) - 1, 20);
        return TimeSpan.FromMilliseconds(Math.Max(MinReconnectDelayMs, Math.Min(delay, Math.Max(0, maxDelayMs))));
    }

    /// <summary>Schedules a reconnect after the backoff, unless one is already scheduled or the consumer is stopping.</summary>
    private void ScheduleReconnect(int connection)
    {
        var cts = _reconnectCts;
        if (_stopping || cts is null || connection != Volatile.Read(ref _connection))
            return; // a message of a closed connection: the reconnect that closed it covers it

        if (Interlocked.CompareExchange(ref _reconnecting, 1, 0) != 0)
            return; // the scheduled reconnect covers this message too

        var attempt = Interlocked.Increment(ref _failedReconnects);
        var delay = ReconnectDelay(attempt, _options.MaxReconnectDelay);
        _logger?.LogWarning("MQTT consumer on topic {Topic} reconnects in {Delay} ms (reconnect {Attempt} in a row)",
            GetEffectiveTopic(), (long)delay.TotalMilliseconds, attempt);
        _reconnectTask = Task.Run(() => ReconnectAsync(delay, cts.Token));
    }

    private async Task ReconnectAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _reconnecting, 0);
            return;
        }

        var client = _client;
        if (client is null || ct.IsCancellationRequested)
        {
            Volatile.Write(ref _reconnecting, 0);
            return;
        }

        // A new connection from here: the messages of the old one are no longer acknowledged (the broker sends them again).
        var connection = Interlocked.Increment(ref _connection);
        try
        {
            if (client.IsConnected)
                await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder()
                    .WithReason(MqttClientDisconnectOptionsReason.NormalDisconnection)
                    .Build(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "MQTT: disconnect before the reconnect failed");
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _reconnecting, 0);
            return;
        }

        // The disconnect covers every message that failed until now; a message the broker sends again on the new
        // connection may fail before this method returns and must be able to schedule the next reconnect.
        Volatile.Write(ref _reconnecting, 0);

        try
        {
            var result = await client.ConnectAsync(client.Options, ct).ConfigureAwait(false);

            // The subscription is part of a kept session; subscribing again would make the broker send the retained
            // message of the topic again.
            if (!result.IsSessionPresent)
            {
                _logger?.LogWarning(
                    "MQTT: the broker did not keep the session of the consumer on topic {Topic}: the failed message and " +
                    "the other unacknowledged ones are not sent again; subscribing again", GetEffectiveTopic());
                await client.SubscribeAsync(BuildSubscribeOptions(), ct).ConfigureAwait(false);
            }
            else
            {
                _logger?.LogInformation("MQTT consumer on topic {Topic} connected again (connection {Connection})",
                    GetEffectiveTopic(), connection);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "MQTT: reconnect after a failed message failed; trying again");
            // The client does not connect again on its own after a disconnect it was asked for.
            ScheduleReconnect(connection);
        }
    }

    /// <summary>
    /// The span of one message. The trace context travels in MQTT 5 user properties and is read only when this
    /// connection speaks v5; without it (or under 3.1.1) the span is a root, never a child of the activity the
    /// client's receive loop holds.
    /// </summary>
    private TransportSpan StartReceiveSpan(MqttApplicationMessage message)
    {
        TraceHeaderReader<MqttApplicationMessage> read = _client?.Options?.ProtocolVersion == MqttProtocolVersion.V500
            ? ReadUserProperty
            : static (_, _) => null;
        return RouteTelemetryExtensions.StartConsumerSpan(
            (_endpoint.Component as ComponentBase)?.Context,
            $"{message.Topic} receive", ActivityKind.Consumer, "messaging.system", "mqtt",
            _endpoint.Uri.NormalizedKey, message, read,
            destination: message.Topic, operation: "receive");
    }

#pragma warning disable CS0618 // MQTTnet marks Value as obsolete in favor of ValueBuffer
    private static string? ReadUserProperty(MqttApplicationMessage message, string name)
        => message.UserProperties?.FirstOrDefault(p => p.Name == name)?.Value;
#pragma warning restore CS0618

    private Exchange CreateExchange(MqttApplicationMessage message)
    {
        // Body: raw payload bytes (consumers pass byte[], deserialization is deferred)
        object? body = message.Payload.Length > 0
            ? message.Payload.ToArray()
            : null;

        var exchange = Exchange.Create(new Message(body), _endpoint.ScopeFactory);

        exchange.In.Headers[MqttHeaders.Topic] = message.Topic;
        exchange.In.Headers[MqttHeaders.Qos] = (int)message.QualityOfServiceLevel;
        exchange.In.Headers[MqttHeaders.Retain] = message.Retain;

        if (message.ContentType != null)
        {
            exchange.In.Headers[MqttHeaders.ContentType] = message.ContentType;
            exchange.In.ContentType = message.ContentType;
        }

        if (message.ResponseTopic != null)
            exchange.In.Headers[MqttHeaders.ResponseTopic] = message.ResponseTopic;

        if (message.CorrelationData is { Length: > 0 })
            exchange.In.Headers[MqttHeaders.CorrelationData] = Encoding.UTF8.GetString(message.CorrelationData);

        if (message.MessageExpiryInterval > 0)
            exchange.In.Headers[MqttHeaders.MessageExpiryInterval] = (int)message.MessageExpiryInterval;

        if (_options.Broker != null)
            exchange.In.Headers[MqttHeaders.Broker] = _options.Broker;

        if (_options.ClientId != null)
            exchange.In.Headers[MqttHeaders.ClientId] = _options.ClientId;

        // MQTT 5.0 User Properties → Dictionary
        if (message.UserProperties is { Count: > 0 })
        {
            var userProps = new Dictionary<string, string>(message.UserProperties.Count);
#pragma warning disable CS0618 // MQTTnet marks Value as obsolete in favor of ValueBuffer
            foreach (var prop in message.UserProperties)
                userProps[prop.Name] = prop.Value;
#pragma warning restore CS0618
            exchange.In.Headers[MqttHeaders.UserProperties] = userProps;
        }

        return exchange;
    }

    private MqttClientSubscribeOptions BuildSubscribeOptions()
        => new MqttClientSubscribeOptionsBuilder().WithTopicFilter(BuildTopicFilter()).Build();

    private MqttTopicFilter BuildTopicFilter()
    {
        var topic = GetEffectiveTopic();
        var qos = _options.Qos switch
        {
            0 => MqttQualityOfServiceLevel.AtMostOnce,
            1 => MqttQualityOfServiceLevel.AtLeastOnce,
            2 => MqttQualityOfServiceLevel.ExactlyOnce,
            _ => MqttQualityOfServiceLevel.AtMostOnce
        };

        return new MqttTopicFilter { Topic = topic, QualityOfServiceLevel = qos };
    }

    private string GetEffectiveTopic()
    {
        var topic = _endpoint.Topic;

        // MQTT 5.0 shared subscriptions: $share/{group}/{topic}
        if (_options.SharedSubscription != null)
            return $"$share/{_options.SharedSubscription}/{topic}";

        return topic;
    }

    private MqttBrokerOptions ResolveBrokerOptions()
    {
        if (_options.Broker != null)
        {
            var registry = _endpoint.MqttComponent.BrokerRegistry
                ?? throw new InvalidOperationException(
                    $"Broker '{_options.Broker}' is specified but no IMqttBrokerRegistry is registered.");

            return registry.GetOptions(_options.Broker);
        }

        if (_options.Server != null)
        {
            return new MqttBrokerOptions
            {
                Server = _options.Server,
                Port = _options.Port > 0 ? _options.Port : 1883,
                Username = _options.Username,
                Password = _options.Password,
                ClientId = _options.ClientId,
                UseTls = _options.UseTls,
                KeepAlive = _options.KeepAlive,
                CleanSession = _options.CleanSession,
                SessionExpiryInterval = _options.SessionExpiryInterval
            };
        }

        throw new InvalidOperationException("Either Broker or Server must be configured.");
    }
}
