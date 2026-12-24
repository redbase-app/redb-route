using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using redb.Route.Abstractions;

namespace redb.Route.Core;

/// <summary>
/// Base class for endpoints with built-in lightweight statistics tracking.
/// All counters use <see cref="Interlocked"/> for thread safety with zero lock contention.
/// Consumers call <see cref="RecordMessageIn"/>/<see cref="RecordMessageOut"/>/<see cref="RecordError()"/>
/// to update counters; external code reads via <see cref="IEndpointStatistics"/>.
/// </summary>
/// <typeparam name="TOptions">Typed options for this endpoint.</typeparam>
public abstract class EndpointBase<TOptions> : IEndpoint, IEndpointStatistics, ISupervisingEndpoint where TOptions : EndpointOptions
{
    /// <inheritdoc />
    public EndpointUri Uri { get; }

    /// <inheritdoc />
    public IComponent Component { get; }

    /// <summary>Typed options bound from URI parameters.</summary>
    protected TOptions Options { get; }

    /// <summary>Scope factory for per-exchange DI scope creation. Set by RouteContext.</summary>
    public IServiceScopeFactory? ScopeFactory { get; set; }

    // ── Statistics fields (Interlocked-based, zero lock contention) ──

    private long _messagesIn;
    private long _messagesOut;
    private long _errors;
    private long _bytesIn;
    private long _bytesOut;
    private long _rejected;
    private long _cancelled;
    private long _refused;
    private long _lastRefusalTicks;
    private volatile string _lastRefusalMessage = "";
    private long _lastActivityTicks;
    private readonly DateTime _startTime = DateTime.UtcNow;

    // ── Error tracking ──
    private long _lastErrorTicks;
    private volatile string _lastErrorMessage = "";

    // ── Warning tracking ──
    private long _warnings;
    private long _lastWarningTicks;
    private volatile string _lastWarningMessage = "";

    // The values this endpoint knows to be secret, longest first; read on the first recorded text.
    private string[]? _secretValues;

    // A secret this short would mask ordinary words and numbers of the text; it is left to the key=value masking.
    private const int MinSecretLength = 4;

    // ── Processing time (sliding window of last 100 durations in ticks) ──
    private readonly ConcurrentQueue<long> _processingTimes = new();
    private const int MaxProcessingTimesHistory = 100;

    // ── Throughput (sliding window of message timestamps in ticks, 60s) ──
    private readonly ConcurrentQueue<long> _messageTimestamps = new();
    private const int ThroughputWindowSeconds = 60;

    /// <summary>Creates an endpoint with parsed URI, owning component, and bound options.</summary>
    /// <param name="uri">Parsed endpoint URI.</param>
    /// <param name="component">The component that created this endpoint.</param>
    /// <param name="options">Options already bound via BindFromUri and validated.</param>
    protected EndpointBase(EndpointUri uri, IComponent component, TOptions options)
    {
        Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        Component = component ?? throw new ArgumentNullException(nameof(component));
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public abstract IProducer CreateProducer();

    /// <inheritdoc />
    public abstract IConsumer CreateConsumer(IProcessor processor);

    /// <inheritdoc />
    public virtual Task Start(CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task Stop(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>The endpoint for messages and logs: <see cref="EndpointUri.MaskedKey"/>, never a lookup key.</summary>
    public override string ToString() => Uri.MaskedKey;

    // ── IEndpointStatistics — read properties ──

    /// <inheritdoc />
    public long MessagesIn => Interlocked.Read(ref _messagesIn);

    /// <inheritdoc />
    public long MessagesOut => Interlocked.Read(ref _messagesOut);

    /// <inheritdoc />
    public long Errors => Interlocked.Read(ref _errors);

    /// <inheritdoc />
    public long Warnings => Interlocked.Read(ref _warnings);

    /// <inheritdoc />
    public long BytesIn => Interlocked.Read(ref _bytesIn);

    /// <inheritdoc />
    public long BytesOut => Interlocked.Read(ref _bytesOut);

    /// <inheritdoc />
    public long Rejected => Interlocked.Read(ref _rejected);

    /// <inheritdoc />
    public long Cancelled => Interlocked.Read(ref _cancelled);

    /// <inheritdoc />
    public long Refused => Interlocked.Read(ref _refused);

    /// <inheritdoc />
    public long Reconnects => Interlocked.Read(ref _reconnects);

    // ── Connection supervision ──

    // The supervisors whose condition this endpoint's health takes into account; replaced as a whole (copy on write).
    private ConnectionSupervisor[] _supervisors = [];
    private readonly object _supervisorsLock = new();
    private long _reconnects;

    /// <summary>
    /// Creates a <see cref="ConnectionSupervisor"/> for one connection or link of this endpoint, with the context's
    /// <see cref="Configuration.ReconnectOptions"/> (<c>RedbRoute:Reconnect</c>; their defaults when the endpoint has no
    /// context), and registers it (<see cref="Supervise(ConnectionSupervisor)"/>). A consumer creates one per connection
    /// or worker when it starts and removes it with <see cref="Unsupervise"/> when it stops.
    /// </summary>
    /// <param name="name">What is supervised, for logs and the health reason, such as <c>wmq:ORDERS consumer worker 2</c>.</param>
    /// <param name="logger">Logger for the loss and recovery lines.</param>
    public ConnectionSupervisor Supervise(string name, Microsoft.Extensions.Logging.ILogger? logger)
    {
        var options = ((Component as ComponentBase)?.Context as RouteContext)?.ReconnectOptions
                      ?? new Configuration.ReconnectOptions();
        var supervisor = new ConnectionSupervisor(name, options, logger);
        Supervise(supervisor);
        return supervisor;
    }

    /// <summary>
    /// Registers a supervisor: its <see cref="ConnectionSupervisor.Condition"/> becomes part of this endpoint's health (the
    /// worst of all registered supervisors and <see cref="TransportCondition"/>) and its recoveries count in
    /// <see cref="Reconnects"/>. Its losses are not counted in <see cref="Errors"/>: the supervisor's condition shows a loss
    /// while it lasts, so health is Healthy again when the connection is back, and the error rate stays the rate of failed
    /// messages.
    /// </summary>
    public void Supervise(ConnectionSupervisor supervisor)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        supervisor.AttachTo(Masked, () => Interlocked.Increment(ref _reconnects));
        if ((Component as ComponentBase)?.Context is RouteContext context)
            supervisor.EventSink ??= new EndpointConnectionEventSink(context, this, EndpointUri.Sanitize(Uri.BaseKey));
        lock (_supervisorsLock)
        {
            if (Array.IndexOf(_supervisors, supervisor) < 0)
                _supervisors = [.. _supervisors, supervisor];
        }
    }

    /// <summary>Removes a supervisor registered with <see cref="Supervise(ConnectionSupervisor)"/>; its condition no longer counts.</summary>
    public void Unsupervise(ConnectionSupervisor supervisor)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        lock (_supervisorsLock)
            _supervisors = _supervisors.Where(s => !ReferenceEquals(s, supervisor)).ToArray();
    }

    /// <summary>The worst condition of the registered supervisors and <see cref="TransportCondition"/>, or null when none has one.</summary>
    private (EndpointHealthStatus Status, string Reason)? WorstCondition()
    {
        (EndpointHealthStatus Status, string Reason)? worst = null;
        foreach (var supervisor in Volatile.Read(ref _supervisors))
        {
            if (supervisor.Condition is { } condition && (worst is null || condition.Status > worst.Value.Status))
                worst = condition;
        }

        if (TransportCondition is { } transport && (worst is null || transport.Status > worst.Value.Status))
            worst = transport;
        return worst;
    }

    /// <inheritdoc />
    public DateTime? LastRefusalTime
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastRefusalTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <inheritdoc />
    public string LastRefusalMessage => _lastRefusalMessage;

    /// <inheritdoc />
    public DateTime? LastActivity
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastActivityTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <inheritdoc />
    public DateTime StartTime => _startTime;

    /// <inheritdoc />
    public TimeSpan Uptime => DateTime.UtcNow - _startTime;

    /// <inheritdoc />
    public TimeSpan AverageProcessingTime
    {
        get
        {
            // Snapshot the queue — ConcurrentQueue enumerator is safe
            var items = _processingTimes.ToArray();
            if (items.Length == 0) return TimeSpan.Zero;
            var avgTicks = items.Sum() / items.Length;
            return new TimeSpan(avgTicks);
        }
    }

    /// <inheritdoc />
    public double ThroughputPerSecond
    {
        get
        {
            var nowTicks = DateTime.UtcNow.Ticks;
            var cutoff = nowTicks - TimeSpan.TicksPerSecond * ThroughputWindowSeconds;

            // Drain stale entries
            while (_messageTimestamps.TryPeek(out var oldest) && oldest < cutoff)
                _messageTimestamps.TryDequeue(out _);

            var count = _messageTimestamps.Count;
            if (count == 0) return 0.0;

            // Time span from oldest remaining to now
            if (!_messageTimestamps.TryPeek(out var oldestRemaining))
                return 0.0;

            var windowSeconds = (double)(nowTicks - oldestRemaining) / TimeSpan.TicksPerSecond;
            return windowSeconds > 0 ? count / windowSeconds : 0.0;
        }
    }

    /// <inheritdoc />
    public DateTime? LastErrorTime
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastErrorTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <inheritdoc />
    public string LastErrorMessage => _lastErrorMessage;

    /// <inheritdoc />
    public DateTime? LastWarningTime
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastWarningTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <inheritdoc />
    public string LastWarningMessage => _lastWarningMessage;

    /// <inheritdoc />
    public EndpointHealthStatus HealthStatus => GetHealthStatus().Status;

    /// <inheritdoc />
    public string HealthReason => GetHealthStatus().Reason;

    /// <summary>
    /// A state the endpoint knows from its transport and the counters cannot show, such as a broker that blocks the
    /// connection the endpoint sends over. While it is not <c>null</c> it is the endpoint's health status and reason,
    /// unless a registered <see cref="ConnectionSupervisor"/> reports a worse one; when both are <c>null</c> the status is
    /// computed from the counters again.
    /// <para>
    /// Health checks read it on every probe: an override returns a state the endpoint already holds, and never opens a
    /// connection, takes a lock a send holds or does I/O.
    /// </para>
    /// </summary>
    protected virtual (EndpointHealthStatus Status, string Reason)? TransportCondition => null;

    private (EndpointHealthStatus Status, string Reason) GetHealthStatus()
    {
        if (WorstCondition() is { } condition)
            return condition;

        var lastErr = LastErrorTime;
        var msgs = MessagesIn;
        var errs = Errors;

        // Recent errors (last 5 min)
        if (lastErr.HasValue && (DateTime.UtcNow - lastErr.Value).TotalMinutes < 5)
        {
            var rate = msgs > 0 ? errs * 100.0 / msgs : 0;
            if (rate > 10)
                return (EndpointHealthStatus.Critical, $"High error rate: {rate:F1}% ({errs}/{msgs})");

            return (EndpointHealthStatus.Warning, $"Recent errors (last 5 min): {errs} error(s)");
        }

        // No activity for > 10 min (only if there was any activity at all)
        var last = LastActivity;
        if (last.HasValue && (DateTime.UtcNow - last.Value).TotalMinutes > 10)
        {
            var idle = DateTime.UtcNow - last.Value;
            return (EndpointHealthStatus.Warning, $"No activity for {idle.TotalMinutes:F0} min");
        }

        return (EndpointHealthStatus.Healthy, "OK");
    }

    /// <inheritdoc />
    public void ResetStatistics()
    {
        Interlocked.Exchange(ref _messagesIn, 0);
        Interlocked.Exchange(ref _messagesOut, 0);
        Interlocked.Exchange(ref _errors, 0);
        Interlocked.Exchange(ref _bytesIn, 0);
        Interlocked.Exchange(ref _bytesOut, 0);
        Interlocked.Exchange(ref _rejected, 0);
        Interlocked.Exchange(ref _cancelled, 0);
        Interlocked.Exchange(ref _refused, 0);
        Interlocked.Exchange(ref _reconnects, 0);
        Interlocked.Exchange(ref _lastRefusalTicks, 0);
        _lastRefusalMessage = "";
        Interlocked.Exchange(ref _lastActivityTicks, 0);
        Interlocked.Exchange(ref _lastErrorTicks, 0);
        _lastErrorMessage = "";
        Interlocked.Exchange(ref _warnings, 0);
        Interlocked.Exchange(ref _lastWarningTicks, 0);
        _lastWarningMessage = "";
        while (_processingTimes.TryDequeue(out _)) { }
        while (_messageTimestamps.TryDequeue(out _)) { }
    }

    // ── Recording helpers (thread-safe) ──

    /// <summary>Record an incoming message (consumed). Thread-safe.</summary>
    public void RecordMessageIn()
    {
        Interlocked.Increment(ref _messagesIn);
        var nowTicks = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref _lastActivityTicks, nowTicks);

        // Throughput sliding window
        _messageTimestamps.Enqueue(nowTicks);
        var cutoff = nowTicks - TimeSpan.TicksPerSecond * ThroughputWindowSeconds;
        while (_messageTimestamps.TryPeek(out var oldest) && oldest < cutoff)
            _messageTimestamps.TryDequeue(out _);
    }

    /// <summary>Record an outgoing message (produced). Thread-safe.</summary>
    public void RecordMessageOut()
    {
        Interlocked.Increment(ref _messagesOut);
        Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>Record a processing error. Thread-safe.</summary>
    public void RecordError()
    {
        Interlocked.Increment(ref _errors);
        var nowTicks = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref _lastActivityTicks, nowTicks);
        Interlocked.Exchange(ref _lastErrorTicks, nowTicks);
    }

    /// <summary>Record a processing error with exception details. Thread-safe.</summary>
    public void RecordError(Exception exception)
    {
        _lastErrorMessage = Masked(exception.Message);
        RecordError();
    }

    /// <summary>Record a processing warning. Thread-safe.</summary>
    public void RecordWarning()
    {
        Interlocked.Increment(ref _warnings);
        Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);
        Interlocked.Exchange(ref _lastWarningTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>Record a processing warning with message. Thread-safe.</summary>
    public void RecordWarning(string message)
    {
        _lastWarningMessage = Masked(message);
        RecordWarning();
    }

    /// <summary>Record processing time of a single message. Thread-safe.</summary>
    public void RecordProcessingTime(TimeSpan duration)
    {
        _processingTimes.Enqueue(duration.Ticks);
        // Trim beyond history limit — approximate, no lock needed
        while (_processingTimes.Count > MaxProcessingTimesHistory)
            _processingTimes.TryDequeue(out _);
    }

    /// <summary>Record incoming bytes (message body size). Thread-safe.</summary>
    public void RecordBytesIn(long bytes)
    {
        Interlocked.Add(ref _bytesIn, bytes);
    }

    /// <summary>Record outgoing bytes (message body size). Thread-safe.</summary>
    public void RecordBytesOut(long bytes)
    {
        Interlocked.Add(ref _bytesOut, bytes);
    }

    /// <inheritdoc />
    public void RecordRejected()
    {
        Interlocked.Increment(ref _rejected);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Bumps activity but neither the error counter nor the last-error stamp: cancellation must
    /// not feed the health calculation, whose "recent errors" window would otherwise mark an
    /// endpoint degraded for five minutes per closed dashboard tab.
    /// </remarks>
    public void RecordCancelled()
    {
        Interlocked.Increment(ref _cancelled);
        Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Bumps activity and its own stamp, never the error counter or the last-error stamp: a caller's bad request is not
    /// a failure of the endpoint, and must not mark it degraded in the health calculation.
    /// </remarks>
    public void RecordRefused(string reason)
    {
        _lastRefusalMessage = Masked(reason);
        Interlocked.Increment(ref _refused);
        var nowTicks = DateTime.UtcNow.Ticks;
        Interlocked.Exchange(ref _lastActivityTicks, nowTicks);
        Interlocked.Exchange(ref _lastRefusalTicks, nowTicks);
    }

    /// <summary>
    /// <paramref name="text"/> as the endpoint statistics keep it: secret <c>key=value</c> and JSON pairs
    /// and URI passwords masked (<see cref="EndpointUri.RedactSecrets"/>), and every value this endpoint knows to be secret
    /// masked wherever it stands, plain or URL-escaped, such as a bot token in the path of a request URL. The secrets are
    /// the <see cref="SensitiveAttribute"/> options of the endpoint and the URI parameters whose names are sensitive.
    /// </summary>
    internal string Masked(string? text) => WithoutValues(EndpointUri.RedactSecrets(text), SecretValues());

    /// <summary>
    /// <see cref="Masked"/> for the text of a message body (<see cref="EndpointUri.RedactBody"/>), with one more secret:
    /// <paramref name="sentCredential"/>, what the request carried, which the options of the endpoint may hold only as an
    /// expression. For a first part of the body (<paramref name="isWhole"/> is <c>false</c>) the beginning of a secret at
    /// the very end is dropped, since the rest of it is not there to be recognized by.
    /// </summary>
    internal string MaskedBody(string text, bool isWhole, string? sentCredential)
    {
        var secrets = sentCredential is null ? SecretValues() : SecretForms(SecretValues().Append(sentCredential));
        var masked = WithoutValues(EndpointUri.RedactBody(text, isWhole), secrets);
        if (isWhole)
            return masked;
        var tail = secrets.Select(secret => BeginningAtTheEnd(masked, secret)).DefaultIfEmpty().Max();
        return masked[..^tail];
    }

    private static string WithoutValues(string text, string[] secrets)
    {
        if (text.Length == 0)
            return text;
        foreach (var secret in secrets)
            text = text.Replace(secret, EndpointUri.Redacted, StringComparison.Ordinal);
        return text;
    }

    // How many characters at the end of the text are the beginning of the secret.
    private static int BeginningAtTheEnd(string text, string secret)
    {
        var length = Math.Min(text.Length, secret.Length - 1);
        while (length > 0 && !text.AsSpan(text.Length - length).SequenceEqual(secret.AsSpan(0, length)))
            length--;
        return length;
    }

    private string[] SecretValues() => _secretValues ??= SecretForms(Options.SensitiveValues()
        .Concat(Uri.RawParameters.Where(p => EndpointUri.IsSensitiveKey(p.Key)).Select(p => p.Value)));

    // Each secret as it is and URL-escaped, the longest first.
    private static string[] SecretForms(IEnumerable<string> values) => values
        .Where(v => v.Length >= MinSecretLength)
        .SelectMany(v => new[] { v, System.Uri.EscapeDataString(v) })
        .Distinct(StringComparer.Ordinal)
        .OrderByDescending(v => v.Length)
        .ToArray();

    // ── Utility ──

    /// <summary>Estimate size of exchange body in bytes (for byte-volume tracking).</summary>
    internal static int EstimateBodySize(object? body)
    {
        if (body is null) return 0;
        if (body is string str) return Encoding.UTF8.GetByteCount(str);
        if (body is byte[] bytes) return bytes.Length;
        if (body is ReadOnlyMemory<byte> rom) return rom.Length;
        if (body is ArraySegment<byte> seg) return seg.Count;
        // A stream is measured by its length when it has one; a forward-only stream cannot be measured without reading
        // it, and serializing the stream object would count its properties, not its content.
        if (body is Stream stream) return stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0;

        // Any other object counts as 0, as Camel counts no bytes at all: serializing it on every exchange only to count
        // the bytes of the result doubled the serialization cost of an object route.
        return 0;
    }
}
