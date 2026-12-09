using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;

namespace redb.Route.Core;

/// <summary>
/// Base class for connection-based producers.
/// Handles: started guard, logger resolution, Start/Stop lifecycle.
/// Subclasses implement <see cref="ConnectAsync"/> and optionally override <see cref="DisconnectAsync"/>.
/// </summary>
public abstract class ConnectableProducer : IProducer
{
    private int _started; // 0 = stopped, 1 = fully started (ConnectAsync completed)
    private readonly object _startLock = new();
    private Task? _startTask;
    private ILogger? _logger;

    /// <summary>The endpoint this producer sends to.</summary>
    protected abstract IEndpoint ProducerEndpoint { get; }

    /// <summary>Display name for logging (e.g. "http:https://api.example.com", "kafka:orders").</summary>
    protected abstract string ProducerName { get; }

    /// <summary>Logger resolved from the component.</summary>
    protected ILogger? Logger => _logger ??= (ProducerEndpoint.Component as ComponentBase)?.Logger;

    /// <summary>Whether the producer has been started.</summary>
    public bool IsStarted => Volatile.Read(ref _started) == 1;

    // ── IProducer lifecycle ──

    /// <inheritdoc />
    public Task Start(CancellationToken ct = default)
    {
        // Single-flight: the first caller creates the start task; concurrent callers await the SAME
        // task rather than each starting their own. Crucially, IsStarted flips to true only AFTER
        // ConnectAsync completes (see StartCoreAsync), so a racing Process()/EnsureStarted() can never
        // observe a half-initialised producer (e.g. a Redis producer whose _db is not yet assigned).
        lock (_startLock)
        {
            return _startTask ??= StartCoreAsync(ct);
        }
    }

    private async Task StartCoreAsync(CancellationToken ct)
    {
        try
        {
            await ConnectAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _started, 1); // observable as started ONLY now that resources are ready
            Logger?.LogInformation("{Producer} started.", EndpointUri.ForLog(ProducerName, Logger));
        }
        catch
        {
            // Let a later Start() retry a failed cold start instead of caching the failure forever.
            lock (_startLock) { _startTask = null; }
            throw;
        }
    }

    /// <inheritdoc />
    public async Task Stop(CancellationToken ct = default)
    {
        Task? startInFlight;
        lock (_startLock)
        {
            startInFlight = _startTask;
            _startTask = null;
        }
        if (startInFlight is null) return; // never started

        // Let a concurrent start settle before tearing down (ignore its failure — nothing connected).
        try { await startInFlight.ConfigureAwait(false); } catch { /* start failed */ }

        if (Interlocked.CompareExchange(ref _started, 0, 1) != 1) return;

        // A reconnect in flight finishes first, so a connection it opens is closed here rather than left open after the
        // stop; a send that waits for one finds the producer stopped.
        await _reconnectLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await DisconnectAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _reconnectLock.Release();
        }
        ReleaseSupervisor();
        Logger?.LogInformation("{Producer} stopped.", EndpointUri.ForLog(ProducerName, Logger));
    }

    // ── Lost connection ──

    private ConnectionSupervisor? _supervisor;
    private readonly object _supervisorLock = new();
    private readonly SemaphoreSlim _reconnectLock = new(1, 1);

    /// <summary>
    /// The supervisor of this producer's connection, created on first use with the context's reconnect options
    /// (<c>RedbRoute:Reconnect</c>) and registered with the endpoint, so a lost connection shows in the endpoint's health.
    /// A producer that never calls <see cref="MarkConnectionLost"/> behaves as before; a stop removes the supervisor.
    /// </summary>
    protected ConnectionSupervisor Supervisor
    {
        get
        {
            lock (_supervisorLock)
            {
                return _supervisor ??= ProducerEndpoint is ISupervisingEndpoint endpoint
                    ? endpoint.Supervise(ProducerName, Logger)
                    : new ConnectionSupervisor(ProducerName, new Configuration.ReconnectOptions(), Logger);
            }
        }
    }

    /// <summary>
    /// Reports that the connection is lost: from a send, a reply loop, a transacted action's commit or a client callback.
    /// The first report of a loss calls <see cref="OnConnectionLost"/>, so the producer fails what waits on the connection
    /// once; the next <see cref="EnsureConnectedAsync"/> reconnects. Nothing is sent again: a send that failed this way may
    /// or may not have arrived.
    /// </summary>
    protected internal void MarkConnectionLost(Exception cause)
    {
        if (Supervisor.Lost(cause))
            OnConnectionLost(cause);
    }

    /// <summary>Fails what waits on the lost connection, such as pending request-reply calls. Default: nothing.</summary>
    protected virtual void OnConnectionLost(Exception cause) { }

    /// <summary>
    /// Called by <see cref="Process"/> before it sends: when the connection was marked lost, either fails at once while
    /// the next attempt is not due yet ("the next reconnect attempt is due in N s"), or runs <see cref="DisconnectAsync"/>
    /// and <see cref="ConnectAsync"/> again, one caller at a time; concurrent sends wait for that attempt. A failed attempt
    /// grows the pause; a successful one reports the connection restored. Returns at once while connected.
    /// </summary>
    protected async Task EnsureConnectedAsync(CancellationToken ct)
    {
        var supervisor = Volatile.Read(ref _supervisor);
        if (supervisor is null || supervisor.State == ConnectionState.Connected)
            return;

        await _reconnectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureStarted(); // stopped while this send waited: no reconnect behind the stop
            if (supervisor.State == ConnectionState.Connected)
                return;

            var dueIn = supervisor.DueIn;
            if (dueIn > TimeSpan.Zero)
                throw new InvalidOperationException(
                    $"{ProducerName}: the connection was lost; the next reconnect attempt is due in {ConnectionSupervisor.FormatDuration(dueIn)}." +
                    (supervisor.LastFailure is { Length: > 0 } failure ? $" Last failure: {failure}" : string.Empty));

            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await ConnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
                if (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    supervisor.Failed(ex);
                throw;
            }

            supervisor.Restored();
        }
        finally
        {
            _reconnectLock.Release();
        }
    }

    private void ReleaseSupervisor()
    {
        ConnectionSupervisor? supervisor;
        lock (_supervisorLock)
        {
            supervisor = _supervisor;
            _supervisor = null;
        }

        if (supervisor is not null && ProducerEndpoint is ISupervisingEndpoint endpoint)
            endpoint.Unsupervise(supervisor);
    }

    // ── Abstract / virtual hooks ──

    /// <summary>
    /// Set up connection/resources. Awaited by Start() to completion <b>before</b> IsStarted flips to
    /// true, so subclasses may assign their fields here knowing no Process() can run until it returns.
    /// </summary>
    protected abstract Task ConnectAsync(CancellationToken ct);

    /// <summary>Tear down connection/resources. Called from Stop() after the started flag is cleared.</summary>
    protected virtual Task DisconnectAsync(CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public abstract Task Process(IExchange exchange, CancellationToken ct = default);

    /// <summary>Throws <see cref="InvalidOperationException"/> if the producer has not been started.</summary>
    protected void EnsureStarted()
    {
        if (!IsStarted)
            throw new InvalidOperationException($"{ProducerName} has not been started. Call Start() first.");
    }
}
