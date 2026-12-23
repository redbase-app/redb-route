using System.Diagnostics;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Telemetry;

namespace redb.Route.SignalR;

/// <summary>
/// SignalR producer. Two modes:
/// <list type="bullet">
/// <item><description><b>Client</b>: Uses <see cref="HubConnection"/> to connect to a remote SignalR hub and invoke methods.</description></item>
/// <item><description><b>Server</b>: Uses <see cref="IHubContext{THub}"/> to broadcast messages to clients of the local hub.</description></item>
/// </list>
/// </summary>
public class SignalRProducer : ConnectableProducer
{
    private readonly SignalREndpoint _endpoint;
    private readonly SignalREndpointOptions _options;
    private HubConnection? _hubConnection;
    private IHubContext<RedbBridgeHub>? _hubContext;

    /// <summary>Creates a SignalR producer.</summary>
    public SignalRProducer(SignalREndpoint endpoint, SignalREndpointOptions options)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    protected override IEndpoint ProducerEndpoint => _endpoint;

    /// <inheritdoc />
    // The name reaches the log as "producer started", so a URI carrying userinfo must not print
    // its password there.
    protected override string ProducerName =>
        $"signalr:{_options.Mode}:{EndpointUri.Sanitize(_endpoint.BuildClientUrl())}";

    /// <summary>The logged producer name, so a test can pin the masking.</summary>
    internal string DiagnosticName => ProducerName;

    /// <inheritdoc />
    protected override async Task ConnectAsync(CancellationToken ct)
    {
        if (_options.Mode == SignalRMode.Client)
            await StartClientMode(ct).ConfigureAwait(false);
        else
            StartServerMode();
    }

    /// <inheritdoc />
    protected override async Task DisconnectAsync(CancellationToken ct)
    {
        if (_hubConnection is not null)
        {
            try
            {
                await _hubConnection.StopAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger?.LogDebug(ex, "SignalR: error stopping hub connection");
            }

            await _hubConnection.DisposeAsync().ConfigureAwait(false);
            _hubConnection = null;
        }

        _hubContext = null;
    }

    /// <inheritdoc />
    public override async Task Process(IExchange exchange, CancellationToken ct = default)
    {
        EnsureStarted();

        using var activity = RouteTelemetryExtensions.StartTransportSpan(
            (_endpoint.Component as ComponentBase)?.Context,
            $"signalr {_options.Mode} {_options.Method}", ActivityKind.Producer,
            "messaging.system", "signalr",
            _endpoint.Uri.MaskedKey,
            destination: _endpoint.HubPath,
            operation: _options.Mode.ToString());

        try
        {
            if (_options.Mode == SignalRMode.Client)
                await ProcessClientMode(exchange, ct).ConfigureAwait(false);
            else
                await ProcessServerMode(exchange, ct).ConfigureAwait(false);

            // MessagesOut is recorded by the core (ToProcessor / the template) - ownership audit.
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Only our own token cancelling the send is a stop; any other failure marks the span.
            activity.RecordFailure(ex);
            Logger?.LogError(ex, "SignalR send failed: hub={HubPath}, method={Method}, mode={Mode}",
                _endpoint.HubPath, _options.Method, _options.Mode);
            throw; // the core records the error against this endpoint
        }
    }

    // ── Client mode ─────────────────────────────────────────────────

    private async Task StartClientMode(CancellationToken ct)
    {
        var url = _endpoint.BuildClientUrl();

        var builder = new HubConnectionBuilder()
            .WithUrl(url, connectionOptions =>
            {
                // Configure transport
                connectionOptions.Transports = _options.Transport switch
                {
                    SignalRTransport.ServerSentEvents => HttpTransportType.ServerSentEvents,
                    SignalRTransport.LongPolling => HttpTransportType.LongPolling,
                    _ => HttpTransportType.WebSockets
                };

                // Configure access token
                if (_options.AccessToken is not null)
                {
                    var token = _options.AccessToken;
                    connectionOptions.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }

                // Explicit and opt-in. This used to fire when ssl=false, on the theory that "TLS
                // was not asked for, so there is nothing to check" — but the handler covers the
                // whole SignalR transport, negotiate and redirects included, so an http:// hub
                // that redirected to https:// was accepted with any certificate at all.
                if (_options.TrustAllCertificates)
                {
                    connectionOptions.HttpMessageHandlerFactory = handler =>
                    {
                        if (handler is HttpClientHandler clientHandler)
                            clientHandler.ServerCertificateCustomValidationCallback =
                                HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
                        return handler;
                    };

                    // The handler above covers negotiate and the long-polling / SSE transports;
                    // the WebSocket upgrade runs on its own ClientWebSocket and needs its own
                    // callback, or the connection dies at the upgrade with UntrustedRoot.
                    connectionOptions.WebSocketConfiguration = ws =>
                        ws.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                }
            });

        if (_options.Reconnect)
            builder.WithAutomaticReconnect(BuildRetryPolicy());

        _hubConnection = builder.Build();
        await _hubConnection.StartAsync(ct).ConfigureAwait(false);
    }

    private async Task ProcessClientMode(IExchange exchange, CancellationToken ct)
    {
        if (_hubConnection is null or { State: not HubConnectionState.Connected })
        {
            if (_options.Reconnect && _hubConnection is not null)
            {
                await _hubConnection.StartAsync(ct).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidOperationException("Hub connection lost and reconnect is disabled.");
            }
        }

        var method = ResolveMethod(exchange);
        var body = exchange.In.Body;

        if (_options.Bridge)
        {
            // Bridge mode: route through RedbBridgeHub's single "Invoke(string method, object?[]? args)" entry point.
            // Used when connecting to our own hub (redb.Route route-to-route).
            var hubArgs = body switch
            {
                object?[] argsArray => argsArray,
                not null => new object?[] { body },
                _ => null
            };

            if (_options.InOut)
            {
                var result = await _hubConnection!.InvokeCoreAsync<object?>("Invoke", [method, hubArgs], ct).ConfigureAwait(false);
                var outMsg = new Message(result);
                outMsg.Headers[SignalRHeaders.Method] = method;
                exchange.Out = outMsg;
            }
            else
            {
                await _hubConnection!.SendCoreAsync("Invoke", [method, hubArgs], ct).ConfigureAwait(false);
            }
        }
        else
        {
            // Direct mode: call the hub method by its actual name.
            // Used when connecting to an external (third-party) SignalR hub.
            var directArgs = body switch
            {
                object?[] argsArray => argsArray,
                not null => [body],
                _ => Array.Empty<object?>()
            };

            if (_options.InOut)
            {
                var result = await _hubConnection!.InvokeCoreAsync<object?>(method, directArgs, ct).ConfigureAwait(false);
                var outMsg = new Message(result);
                outMsg.Headers[SignalRHeaders.Method] = method;
                exchange.Out = outMsg;
            }
            else
            {
                await _hubConnection!.SendCoreAsync(method, directArgs, ct).ConfigureAwait(false);
            }
        }
    }

    // ── Server mode ─────────────────────────────────────────────────

    private void StartServerMode()
    {
        // Find the consumer's WebApplication to get IHubContext
        // Server-mode producer needs the consumer running on the same endpoint
        var consumer = FindConsumer();
        if (consumer?.HubServices is null)
            throw new InvalidOperationException(
                "Server-mode producer requires a running SignalR consumer on the same endpoint. " +
                "Ensure From(\"signalr:...\") is started before To(\"signalr:...?mode=server\").");

        _hubContext = consumer.HubServices.GetRequiredService<IHubContext<RedbBridgeHub>>();
    }

    private async Task ProcessServerMode(IExchange exchange, CancellationToken ct)
    {
        if (_hubContext is null)
            throw new InvalidOperationException("IHubContext not available. Is the consumer running?");

        var method = ResolveMethod(exchange);
        var body = exchange.In.Body;
        var args = body is object?[] argsArray ? argsArray : body is not null ? [body] : Array.Empty<object?>();

        var clients = ResolveTargetClients(exchange);
        await clients.SendCoreAsync(method, args, ct).ConfigureAwait(false);
    }

    private IClientProxy ResolveTargetClients(IExchange exchange)
    {
        var targetType = ResolveHeaderString(exchange, SignalRHeaders.Target)
                      ?? _options.ResolveOption(_options.TargetType, exchange) ?? _options.TargetType;
        var group = ResolveHeaderString(exchange, SignalRHeaders.Group)
                 ?? _options.ResolveOption(_options.TargetGroup, exchange);
        var connectionId = ResolveHeaderString(exchange, SignalRHeaders.TargetConnection);
        var userId = ResolveHeaderString(exchange, SignalRHeaders.TargetUser);

        // A target that cannot be resolved is refused: falling back to every client would hand a message meant for one
        // recipient to all of them.
        return targetType.ToUpperInvariant() switch
        {
            "ALL" => _hubContext!.Clients.All,
            "GROUP" => _hubContext!.Clients.Group(group ?? throw MissingTarget(targetType,
                $"the header {SignalRHeaders.Group} or the option targetGroup")),
            "USER" => _hubContext!.Clients.User(userId ?? throw MissingTarget(targetType,
                $"the header {SignalRHeaders.TargetUser}")),
            "CONNECTION" => _hubContext!.Clients.Client(connectionId ?? throw MissingTarget(targetType,
                $"the header {SignalRHeaders.TargetConnection}")),
            _ => throw new InvalidOperationException(
                $"SignalR server-mode producer: unknown target '{targetType}'; expected {SignalREndpointOptions.TargetTypes}. " +
                "The message was not sent.")
        };
    }

    private static InvalidOperationException MissingTarget(string targetType, string missing) =>
        new($"SignalR server-mode producer: target '{targetType}' needs {missing}. The message was not sent.");

    // ── Helpers ──────────────────────────────────────────────────────

    private string ResolveMethod(IExchange exchange)
    {
        if (exchange.In.Headers.TryGetValue(SignalRHeaders.Method, out var m) && m is string method
            && !string.IsNullOrEmpty(method))
            return method;

        if (_options.Method is not null)
            return _options.ResolveOption(_options.Method, exchange) ?? _options.Method;

        throw new InvalidOperationException(
            "No method specified. Set 'method' in URI or signalR.Method header on exchange.");
    }

    private static string? ResolveHeaderString(IExchange exchange, string header)
    {
        if (exchange.In.Headers.TryGetValue(header, out var val) && val is string s && !string.IsNullOrEmpty(s))
            return s;
        return null;
    }

    private SignalRConsumer? FindConsumer()
    {
        // The endpoint caches consumers/producers. Walk the route context to find the consumer
        // sharing our endpoint URI. For now, store on the endpoint itself.
        return _endpoint.Component is SignalRComponent comp
            ? comp.GetConsumer(_options.Host, _options.Port, _endpoint.HubPath)
            : null;
    }

    private IRetryPolicy BuildRetryPolicy()
    {
        return new RedbRetryPolicy(_options.ReconnectInterval, _options.MaxReconnectAttempts);
    }

    /// <summary>Simple retry policy with configurable interval and max attempts.</summary>
    private sealed class RedbRetryPolicy : IRetryPolicy
    {
        private readonly int _intervalMs;
        private readonly int _maxAttempts;

        public RedbRetryPolicy(int intervalMs, int maxAttempts)
        {
            _intervalMs = intervalMs;
            _maxAttempts = maxAttempts;
        }

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            if (_maxAttempts > 0 && retryContext.PreviousRetryCount >= _maxAttempts)
                return null;

            return TimeSpan.FromMilliseconds(_intervalMs);
        }
    }
}
