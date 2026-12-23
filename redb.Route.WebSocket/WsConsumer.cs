using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Http;
using redb.Route.Telemetry;

namespace redb.Route.WebSocket;

/// <summary>
/// WebSocket consumer. Embedded Kestrel-based WebSocket server that accepts connections,
/// receives message frames, and dispatches them into the route processor pipeline.
/// <para>Supports text and binary frames, subprotocol negotiation, MaxConnections throttling,
/// and InOut exchange pattern for sending response frames back.</para>
/// </summary>
public sealed class WsConsumer : IConsumer
{
    private readonly WsEndpoint _endpoint;
    public IEndpoint Endpoint => _endpoint;
    private readonly IProcessor _processor;
    private readonly WsEndpointOptions _options;
    private readonly Encoding _encoding;
    private SharedHttpServerManager? _serverManager;
    private RouteRegistration? _registration;
    private long _processedCount;
    private readonly ConcurrentDictionary<string, System.Net.WebSockets.WebSocket> _clients = new();
    private readonly SemaphoreSlim? _connectionSemaphore;
    private CancellationTokenSource? _cts;
    private readonly InflightDrainGuard _drain = new();

    private ILogger? _logger;

    /// <summary>Creates a WebSocket consumer.</summary>
    public WsConsumer(WsEndpoint endpoint, IProcessor processor, WsEndpointOptions options)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _encoding = Encoding.GetEncoding(options.Encoding);
        _logger = (endpoint.Component as ComponentBase)?.Logger;

        if (options.MaxConnections > 0)
            _connectionSemaphore = new SemaphoreSlim(options.MaxConnections, options.MaxConnections);
    }

    /// <summary>Number of messages successfully processed.</summary>
    public long ProcessedCount => Interlocked.Read(ref _processedCount);

    /// <summary>Number of currently connected WebSocket clients.</summary>
    public int ActiveConnections => _clients.Count;

    /// <summary>Ids of the currently connected clients, addressable by a server-mode producer.</summary>
    public IReadOnlyCollection<string> ConnectionIds => _clients.Keys.ToArray();

    /// <summary>The endpoint options, for the component's consumer registry.</summary>
    internal WsEndpointOptions EndpointOptions => _options;

    /// <summary>The path this consumer serves, for the component's consumer registry.</summary>
    internal string ConsumerPath => _endpoint.ConsumerPath;

    /// <summary>
    /// Pushes a frame into connected clients: one of them when <paramref name="connectionId"/> is
    /// given, all of them otherwise. Returns how many sockets it reached.
    /// </summary>
    internal async Task<int> SendToClients(byte[] data, WebSocketMessageType type,
        string? connectionId, CancellationToken ct)
    {
        var targets = connectionId is null
            ? _clients.ToArray()
            : _clients.TryGetValue(connectionId, out var one)
                ? [new KeyValuePair<string, System.Net.WebSockets.WebSocket>(connectionId, one)]
                : Array.Empty<KeyValuePair<string, System.Net.WebSockets.WebSocket>>();

        if (connectionId is not null && targets.Length == 0)
            throw new InvalidOperationException(
                $"No WebSocket client with connection id '{connectionId}' on {_endpoint.ConsumerPath}. " +
                "The client may have disconnected since the exchange that carried the id.");

        // The clients are served side by side, a bounded number at a time, so a slow one costs the others nothing and
        // a large audience does not open a send per client at once.
        var sent = 0;
        await Parallel.ForEachAsync(targets,
            new ParallelOptions { MaxDegreeOfParallelism = BroadcastParallelism, CancellationToken = ct },
            async (target, token) =>
            {
                if (await SendToClientAsync(target.Key, target.Value, data, type, token).ConfigureAwait(false))
                    Interlocked.Increment(ref sent);
            }).ConfigureAwait(false);

        return sent;
    }

    /// <summary>How many clients one broadcast sends to at the same time.</summary>
    internal const int BroadcastParallelism = 16;

    /// <summary>
    /// Sends one message to one client within <c>sendTimeout</c>. A client that does not take it in time is
    /// disconnected; a closed one is dropped from the registry. Returns whether the message went out.
    /// </summary>
    internal async Task<bool> SendToClientAsync(string id, System.Net.WebSockets.WebSocket socket, ReadOnlyMemory<byte> data,
        WebSocketMessageType type, CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open) return false;
        using var timeout = _options.SendTimeout > 0 ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        timeout?.CancelAfter(_options.SendTimeout);
        try
        {
            await socket.SendAsync(data, type, endOfMessage: true, timeout?.Token ?? ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger?.LogWarning(
                "WebSocket consumer {Path} disconnected client {ConnectionId}: it did not take a message within " +
                "sendTimeout ({SendTimeout} ms)", _endpoint.ConsumerPath, id, _options.SendTimeout);
            try
            {
                socket.Abort();
            }
            catch (ObjectDisposedException)
            {
                // The connection ended meanwhile and its context is gone (on .NET 8 Abort throws then): nothing to abort.
            }
            _clients.TryRemove(id, out _);
            return false;
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
        {
            // One dead socket must not fail a broadcast to everyone else; it is dropped from
            // the registry and its handler's finally will finish the cleanup.
            _logger?.LogDebug(ex, "WebSocket push skipped a closed client: {ConnectionId}", id);
            _clients.TryRemove(id, out _);
            return false;
        }
    }

    /// <summary>The base URL the server is listening on. Available after Start().</summary>
    public string? BaseUrl { get; private set; }

    /// <inheritdoc />
    public async Task Start(CancellationToken ct = default)
    {
        // wss:// without a certificate anywhere refuses to bind — enforced once, by the shared
        // host, which is the only place that sees the endpoint, the connection factory and the
        // host default together.
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _drain.Start(ct);

        try
        {
            // One Kestrel per host:port, shared with HTTP, gRPC, SOAP and AS2 (Ф14 волна 1):
            // the endpoint asked for WebSocket support during its own Start, which runs before
            // any consumer, so the listener is built with the upgrade middleware in place.
            _serverManager = _endpoint.ServerManager;

            // Idempotent: the endpoint already asked for this during its own Start when the route
            // context owns the lifecycle. Repeating it here keeps a hand-built consumer (tests,
            // embedded use) working, and still fails loud if the listener came up without upgrades.
            _serverManager.EnableWebSockets(_options.Host, _options.Port,
                _options.KeepAliveInterval > 0
                    ? TimeSpan.FromMilliseconds(_options.KeepAliveInterval)
                    : null,
                _options.Ssl, _options.SslCertPath, _options.SslCertPassword);

            _registration = _serverManager.RegisterRoute(
                _options.Host, _options.Port, _endpoint.ConsumerPath, methods: null, HandleRequest,
                _options.Ssl, _options.SslCertPath, _options.SslCertPassword);

            // Visible to a server-mode producer only once the listener is up, so a push can never
            // find a consumer that is not actually serving.
            if (_endpoint.Component is WsComponent comp)
                comp.RegisterConsumer(this);

            await _serverManager.EnsureStarted(_options.Host, _options.Port, ct).ConfigureAwait(false);
            BaseUrl = _serverManager.GetBaseUrl(_options.Host, _options.Port) ?? BuildBaseUrl();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "WebSocket consumer Start failed on {Host}:{Port}", _options.Host, _options.Port);
            if (_endpoint.Component is WsComponent failed)
                failed.UnregisterConsumer(this);
            if (_registration is not null)
            {
                _serverManager?.UnregisterRoute(_registration);
                _registration = null;
            }
            _cts?.Dispose(); _cts = null;
            _drain.Dispose();
            throw;
        }

        _logger ??= (_endpoint.Component as ComponentBase)?.Logger;
        _logger?.LogInformation("WebSocket consumer started: {Url}{Path}", BaseUrl, _endpoint.ConsumerPath);
    }

    /// <inheritdoc />
    public async Task Stop(CancellationToken ct = default)
    {
        // A server-mode producer must stop finding us before the sockets start closing.
        if (_endpoint.Component is WsComponent comp)
            comp.UnregisterConsumer(this);

        // Signal cancellation to all handlers: the receive loops exit and stop taking new frames.
        _cts?.Cancel();

        // A stop that fails part-way (a callback of the route throws when the drain cancels it) still cuts the clients
        // off and gives the port back: the failure goes on to the caller after that.
        try
        {
            // Drain in-flight message processing before the listener goes away.
            await _drain.DrainAsync(ct, _logger, "WebSocket").ConfigureAwait(false);
        }
        finally
        {
            // Give up our route; the listener itself stops only when the last route on it is gone,
            // because HTTP/gRPC/SOAP consumers may still be serving the same port.
            if (_registration is not null && _serverManager is not null)
            {
                _serverManager.UnregisterRoute(_registration);
                _registration = null;
                await _serverManager.StopIfEmpty(_options.Host, _options.Port, ct).ConfigureAwait(false);
            }

            // Close any sockets still open (their handlers already left the receive loop).
            foreach (var (id, ws) in _clients)
            {
                ws.Dispose();
                _clients.TryRemove(id, out _);
            }

            _cts?.Dispose();
            _cts = null;
            // The admission semaphore lives as long as the consumer: a route that is stopped and started again uses
            // this consumer once more. It holds no wait handle, so there is nothing to release here.
            _drain.Dispose();
        }
        _logger ??= (_endpoint.Component as ComponentBase)?.Logger;
        _logger?.LogInformation("WebSocket consumer stopped");
    }

    private async Task HandleRequest(HttpContext httpContext)
    {
        if (!httpContext.WebSockets.IsWebSocketRequest)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsync("WebSocket connections only.").ConfigureAwait(false);
            return;
        }

        // Host-supplied authentication, before the upgrade: a rejected handshake never becomes a
        // socket, and an accepted one carries its principal into every exchange it produces. The
        // component's own delegate decides on its paths; without one, the caller is whoever the
        // shared host's resolver (HttpHostingOptions.ResolvePrincipal) identified, if anyone.
        System.Security.Claims.ClaimsPrincipal? principal;
        if ((_endpoint.Component as WsComponent)?.Authenticate is { } authenticate)
        {
            principal = await authenticate(httpContext).ConfigureAwait(false);
            if (principal is null)
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            httpContext.User = principal;
        }
        else
        {
            principal = SharedHttpServerManager.GetResolvedPrincipal(httpContext);
        }

        var userId = principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? principal?.Identity?.Name;

        // Throttle connections
        if (_connectionSemaphore is not null)
            await _connectionSemaphore.WaitAsync(httpContext.RequestAborted).ConfigureAwait(false);

        // The upgrade request is the only place a client can put trace headers; every message span links it.
        var handshake = RouteTelemetryExtensions.ExtractTraceContext(httpContext.Request.Headers,
            static (headers, name) => headers.TryGetValue(name, out var values) ? values.ToString() : null);

        var connectionId = Guid.NewGuid().ToString("N");
        System.Net.WebSockets.WebSocket ws;

        try
        {
            ws = _options.SubProtocol is not null
                ? await httpContext.WebSockets.AcceptWebSocketAsync(_options.SubProtocol).ConfigureAwait(false)
                : await httpContext.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        }
        catch
        {
            _connectionSemaphore?.Release();
            return;
        }

        _clients[connectionId] = ws;

        var remoteEp = httpContext.Connection.RemoteIpAddress is not null
            ? $"{httpContext.Connection.RemoteIpAddress}:{httpContext.Connection.RemotePort}"
            : "unknown";
        var localEp = httpContext.Connection.LocalIpAddress is not null
            ? $"{httpContext.Connection.LocalIpAddress}:{httpContext.Connection.LocalPort}"
            : "unknown";

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(httpContext.RequestAborted, _cts?.Token ?? CancellationToken.None);
            await HandleWebSocket(ws, connectionId, remoteEp, localEp, principal, userId, handshake, linkedCts.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            _connectionSemaphore?.Release();
            ws.Dispose();
            _clients.TryRemove(connectionId, out _);
        }
    }

    private async Task HandleWebSocket(System.Net.WebSockets.WebSocket ws, string connectionId,
        string remoteEp, string localEp, System.Security.Claims.ClaimsPrincipal? principal, string? userId,
        ActivityContext handshake, CancellationToken ct)
    {
        IEnumerable<ActivityLink>? links = handshake == default ? null : [new ActivityLink(handshake)];
        var buffer = new byte[_options.ReceiveBufferSize];

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            byte[] data;
            WebSocketMessageType msgType;

            try
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;

                    if (WsMessageLimitException.Passes(ms.Length, result.Count, _options.MaxMessageSize))
                    {
                        _logger?.LogWarning("WebSocket consumer {Path} closed the connection from {RemoteEndpoint}: {Reason}",
                            _endpoint.ConsumerPath, remoteEp, WsMessageLimitException.Describe(_options.MaxMessageSize));
                        await CloseTooBigAsync(ws).ConfigureAwait(false);
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                data = ms.ToArray();
                msgType = result.MessageType;
            }
            catch (OperationCanceledException) { return; }
            catch (WebSocketException) { return; }

            // Pipeline statistics (MessagesIn/BytesIn/Errors) belong to the core: the routed
            // processor chain is wrapped in StatisticsProcessor, and recording here as well
            // double-counted every frame (the statistics-ownership audit).
            var exchange = BuildExchange(data, msgType, connectionId, remoteEp, localEp, principal, userId);

            // A frame carries no headers: its span is a root linked to the upgrade request, never a child of the
            // connection's activity, which may live for hours.
            using var span = RouteTelemetryExtensions.StartConsumerSpan<object?>(
                (_endpoint.Component as ComponentBase)?.Context,
                $"ws {_endpoint.ConsumerPath} receive", ActivityKind.Consumer, "messaging.system", "websocket",
                _endpoint.Uri.MaskedKey, null, static (_, _) => null,
                destination: _endpoint.ConsumerPath, operation: "receive", links: links);

            _drain.Increment();
            try
            {
                try
                {
                    await _processor.Process(exchange, _drain.ProcessingToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "WebSocket message processing failed: remote={RemoteEndpoint}, type={MessageType}",
                        remoteEp, msgType);
                    exchange.Exception = ex;
                }

                // Our own stop is not a failure; any other cancellation, a timeout inside the route, is.
                if (exchange.Exception is { } failure && !exchange.ExceptionHandled
                    && (failure is not OperationCanceledException || !_drain.ProcessingToken.IsCancellationRequested))
                    span.Activity.RecordFailure(failure);

                // InOut: send response frame (use drain-safe token so response completes during drain)
                if (_options.InOut && exchange.Exception is null && exchange.HasOut && exchange.Out!.Body is not null)
                {
                    if (exchange.Out.Body is IAsyncEnumerable<string> asyncStrings)
                    {
                        await foreach (var chunk in asyncStrings.WithCancellation(_drain.ProcessingToken).ConfigureAwait(false))
                        {
                            if (string.IsNullOrEmpty(chunk)) continue;
                            var bytes = _encoding.GetBytes(chunk);
                            if (!await SendToClientAsync(connectionId, ws, bytes, WebSocketMessageType.Text,
                                    _drain.ProcessingToken).ConfigureAwait(false))
                                break;
                        }
                    }
                    else
                    {
                        var (responseData, responseType) = ResolveResponseBody(exchange);
                        await SendToClientAsync(connectionId, ws, responseData, responseType, _drain.ProcessingToken)
                            .ConfigureAwait(false);
                    }
                }

                Interlocked.Increment(ref _processedCount);

                await exchange.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _drain.Decrement();
            }
        }
    }

    /// <summary>
    /// Sends the close frame 1009, then reads and drops what the other side still sends until its close frame comes,
    /// for two seconds at most: a socket closed with unread data goes out as a reset, and the other side would never
    /// see the 1009. The socket is aborted afterwards in any case.
    /// </summary>
    internal static async Task CloseTooBigAsync(System.Net.WebSockets.WebSocket ws)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Message over maxMessageSize", cts.Token)
                .ConfigureAwait(false);
            var drop = new byte[8192];
            while ((await ws.ReceiveAsync(drop, cts.Token).ConfigureAwait(false)).MessageType != WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The close frame could not go out; the socket is aborted below either way.
        }
        ws.Abort();
    }

    private IExchange BuildExchange(byte[] data, WebSocketMessageType msgType,
        string connectionId, string remoteEp, string localEp,
        System.Security.Claims.ClaimsPrincipal? principal, string? userId)
    {
        object body = msgType == WebSocketMessageType.Text
            ? _encoding.GetString(data)
            : data;

        var message = new Message(body);
        message.Headers[WsHeaders.RemoteAddress] = remoteEp;
        message.Headers[WsHeaders.LocalAddress] = localEp;
        message.Headers[WsHeaders.ConnectionId] = connectionId;
        message.Headers[WsHeaders.MessageType] = msgType == WebSocketMessageType.Text ? "Text" : "Binary";
        message.Headers[WsHeaders.ByteCount] = data.Length.ToString();
        message.Headers[WsHeaders.Ssl] = _options.Ssl.ToString();
        message.Headers[WsHeaders.Path] = _endpoint.ConsumerPath;

        if (_options.SubProtocol is not null)
            message.Headers[WsHeaders.SubProtocol] = _options.SubProtocol;

        if (userId is not null)
            message.Headers[WsHeaders.UserId] = userId;

        var exchange = Exchange.Create(message, _endpoint.ScopeFactory);
        exchange.Pattern = _options.InOut ? ExchangePattern.InOut : ExchangePattern.InOnly;
        ExchangePrincipal.Set(exchange, principal);
        return exchange;
    }

    private (byte[] data, WebSocketMessageType type) ResolveResponseBody(IExchange exchange)
    {
        var outBody = exchange.Out!.Body!;
        return outBody switch
        {
            byte[] bytes => (bytes, WebSocketMessageType.Binary),
            string str => (_encoding.GetBytes(str), WebSocketMessageType.Text),
            _ => (_encoding.GetBytes(outBody.ToString()!), WebSocketMessageType.Text)
        };
    }

    private string BuildBaseUrl()
    {
        var scheme = _options.Ssl ? "wss" : "ws";
        var host = _options.Host == "0.0.0.0" ? "127.0.0.1" : _options.Host;
        return $"{scheme}://{host}:{_options.Port}";
    }
}
