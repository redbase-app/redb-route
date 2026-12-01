using System.Text;

namespace redb.Route.As2.Fluent;

/// <summary>
/// Entry point for the AS2 fluent DSL.
/// <example><code>
/// // Receive server (consumer)
/// From(As2.Receive("/inbound/orders").Host("0.0.0.0").Port(4080).ConnectionFactory("walmart"))
///     .To("direct://process-edi");
///
/// // Send to partner (producer)
/// From("direct://outbound")
///     .To(As2.Send("https://partner.example.com/as2").ConnectionFactory("walmart"));
/// </code></example>
/// </summary>
public static class As2
{
    /// <summary>AS2 receive server on the given HTTP path.</summary>
    public static As2Builder Receive(string path) => new(As2Mode.Receive, path);

    /// <summary>AS2 async-MDN receiver on the given HTTP path (correlates receipts posted back by partners).</summary>
    public static As2Builder ReceiveMdn(string path) => new(As2Mode.Receive, path) { AsMdnReceiver = true };

    /// <summary>AS2 producer that POSTs to the given partner URL.</summary>
    public static As2Builder Send(string url) => new(As2Mode.Send, url);
}

/// <summary>Which side of the AS2 exchange a builder produces.</summary>
internal enum As2Mode
{
    /// <summary>Receive server (consumer).</summary>
    Receive,
    /// <summary>Send client (producer).</summary>
    Send,
}

/// <summary>
/// Fluent builder for AS2 endpoint URIs. Builds a string consumed by <see cref="As2Component.CreateEndpoint"/>.
/// <para>
/// Receive: <c>as2:/path?host=..&amp;port=..</c> — host/port as query, the path kept intact (no first-segment
/// truncation, mirroring the Http listener fix). Send: <c>as2[s]://host[:port]/path</c> — HTTPS maps to the
/// <c>as2s</c> scheme.
/// </para>
/// </summary>
public sealed class As2Builder
{
    private readonly As2Mode _mode;
    private readonly string _target;
    private string? _host;
    private int? _port;
    private string? _connectionFactory;
    private bool _useTls;
    private string? _sslCertPath;
    private string? _sslCertPassword;
    private int? _maxConcurrentRequests;
    private int? _requestQueueLimit;
    private int? _rejectStatusCode;
    private int? _retryAfterSeconds;
    private long? _maxRequestBodySize;
    private long? _maxDecompressedSize;
    private int? _asyncMdnPoolSize;
    private int? _inFlightClaimTimeout;
    private int? _asyncMdnAttempts;
    private int? _asyncMdnRetryDelay;
    private string? _idempotentRepository;
    private bool _streamBody;
    private long? _maxResponseBodySize;

    /// <summary>When set, this receive endpoint accepts async MDN receipts (<c>mode=mdn</c>).</summary>
    internal bool AsMdnReceiver { get; init; }

    internal As2Builder(As2Mode mode, string target)
    {
        _mode = mode;
        _target = target ?? throw new ArgumentNullException(nameof(target));
    }

    /// <summary>Bind host for the receive server (consumer only).</summary>
    public As2Builder Host(string host) { _host = host; return this; }

    /// <summary>Listen port for the receive server (consumer only).</summary>
    public As2Builder Port(int port) { _port = port; return this; }

    /// <summary>Reference a named <see cref="As2ConnectionFactory"/> from the registry instead of inline config.</summary>
    public As2Builder ConnectionFactory(string name) { _connectionFactory = name; return this; }

    /// <summary>
    /// Serve the receive endpoint over TLS. The certificate is the one presented to the trading
    /// partner on the connection — not the S/MIME key that signs the payload. Omit it here to take
    /// the certificate from the named connection factory or from the host default; a TLS receiver
    /// that finds none anywhere refuses to bind.
    /// </summary>
    public As2Builder Tls(string? certPath = null, string? certPassword = null)
    {
        _useTls = true;
        _sslCertPath = certPath;
        _sslCertPassword = certPassword;
        return this;
    }

    /// <summary>
    /// Admission limit (receive endpoint): at most <paramref name="max"/> concurrent pipeline
    /// executions (default 32, 0 = unlimited); overflow beyond the FIFO <paramref name="queue"/> (not given: 32 while
    /// <paramref name="max"/> limits) is shed with 503 + Retry-After before any MIME/crypto work.
    /// </summary>
    public As2Builder MaxConcurrentRequests(int max, int? queue = null)
    {
        _maxConcurrentRequests = max;
        _requestQueueLimit = queue;
        return this;
    }

    /// <summary>Status code of a refused request: shed, or every asynchronous MDN slot taken (default 503).</summary>
    public As2Builder RejectStatusCode(int statusCode) { _rejectStatusCode = statusCode; return this; }

    /// <summary>Retry-After value of a refused request in seconds; 0 = do not send (default 30).</summary>
    public As2Builder RetryAfterSeconds(int seconds) { _retryAfterSeconds = seconds; return this; }

    /// <summary>
    /// Receive endpoint: how many asynchronous MDNs are handled at once (default 20); a message asking for one when
    /// every slot is taken is refused before any work.
    /// </summary>
    public As2Builder AsyncMdnPoolSize(int size) { _asyncMdnPoolSize = size; return this; }

    /// <summary>
    /// Receive endpoint: an asynchronous MDN is posted at most <paramref name="attempts"/> times (default 3), the first
    /// retry after <paramref name="delayMs"/> milliseconds (default 5000), doubled for each one after it.
    /// </summary>
    public As2Builder AsyncMdnRetry(int attempts, int delayMs)
    {
        _asyncMdnAttempts = attempts;
        _asyncMdnRetryDelay = delayMs;
        return this;
    }

    /// <summary>Receive endpoint: a named IIdempotentRepository that remembers received Message-IDs, so a resend is not delivered twice.</summary>
    public As2Builder IdempotentRepository(string name) { _idempotentRepository = name; return this; }

    /// <summary>
    /// Receive endpoint, with an idempotent repository: milliseconds after which an unconfirmed claim of a Message-ID is
    /// taken over (default 600000); a copy arriving while a younger claim is in flight is refused as busy.
    /// </summary>
    public As2Builder InFlightClaimTimeout(int milliseconds) { _inFlightClaimTimeout = milliseconds; return this; }

    /// <summary>Receive endpoint: hand the payload to the route as a spooled <c>Stream</c> instead of <c>byte[]</c>.</summary>
    public As2Builder StreamBody(bool streamBody = true) { _streamBody = streamBody; return this; }

    /// <summary>Receive endpoint: the largest request body accepted, in bytes (default 100 MB); larger is answered 413.</summary>
    public As2Builder MaxRequestBodySize(long bytes) { _maxRequestBodySize = bytes; return this; }

    /// <summary>
    /// Receive endpoint: the most bytes a compressed message may inflate to; past it the message is refused with
    /// <c>decompression-failed</c>. Unset: <see cref="MaxRequestBodySize"/>.
    /// </summary>
    public As2Builder MaxDecompressedSize(long bytes) { _maxDecompressedSize = bytes; return this; }

    /// <summary>Send endpoint: the largest response (synchronous MDN) read, in bytes (default 4 MB).</summary>
    public As2Builder MaxResponseBodySize(long bytes) { _maxResponseBodySize = bytes; return this; }

    /// <summary>Builds the AS2 URI string.</summary>
    public string Build() => _mode == As2Mode.Receive ? BuildReceive() : BuildSend();

    private string BuildReceive()
    {
        // Keep the path intact incl. its leading slash — the first segment must NOT be dropped
        // (see the Http ConsumerPath fix). host/port travel as query parameters.
        var path = _target.StartsWith('/') ? _target : "/" + _target;
        var sb = new StringBuilder("as2:").Append(path);
        var sep = '?';
        void Add(string k, string v) { sb.Append(sep).Append(k).Append('=').Append(Uri.EscapeDataString(v)); sep = '&'; }

        if (_host is not null) Add("host", _host);
        if (_port is not null) Add("port", _port.Value.ToString());
        if (_connectionFactory is not null) Add("connectionFactory", _connectionFactory);
        if (_useTls) Add("useTls", "true");
        if (_sslCertPath is not null) Add("sslCertPath", _sslCertPath);
        if (_sslCertPassword is not null) Add("sslCertPassword", _sslCertPassword);
        if (_maxConcurrentRequests is { } max) Add("maxConcurrentRequests", max.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_requestQueueLimit is { } queue) Add("requestQueueLimit", queue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_rejectStatusCode is { } rsc) Add("rejectStatusCode", rsc.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_retryAfterSeconds is { } ras) Add("retryAfterSeconds", ras.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_maxRequestBodySize is { } mrb) Add("maxRequestBodySize", mrb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_maxDecompressedSize is { } mds) Add("maxDecompressedSize", mds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_asyncMdnPoolSize is { } amp) Add("asyncMdnPoolSize", amp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_asyncMdnAttempts is { } ama) Add("asyncMdnAttempts", ama.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_asyncMdnRetryDelay is { } amd) Add("asyncMdnRetryDelay", amd.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_streamBody) Add("streamBody", "true");
        if (_idempotentRepository is not null) Add("idempotentRepository", _idempotentRepository);
        if (_inFlightClaimTimeout is { } ict) Add("inFlightClaimTimeout", ict.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (AsMdnReceiver) Add("mode", "mdn");
        return sb.ToString();
    }

    private string BuildSend()
    {
        // Map the partner URL scheme onto as2/as2s so the component is selected; TLS is carried by the scheme.
        var scheme = "as2";
        var rest = _target;
        if (rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { scheme = "as2s"; rest = rest["https://".Length..]; }
        else if (rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { rest = rest["http://".Length..]; }
        else if (rest.StartsWith("as2s://", StringComparison.OrdinalIgnoreCase)) { scheme = "as2s"; rest = rest["as2s://".Length..]; }
        else if (rest.StartsWith("as2://", StringComparison.OrdinalIgnoreCase)) { rest = rest["as2://".Length..]; }

        var sb = new StringBuilder(scheme).Append("://").Append(rest);
        var sep = rest.Contains('?') ? '&' : '?';
        void Add(string k, string v) { sb.Append(sep).Append(k).Append('=').Append(Uri.EscapeDataString(v)); sep = '&'; }

        if (_connectionFactory is not null) Add("connectionFactory", _connectionFactory);
        if (_maxResponseBodySize is { } mrs) Add("maxResponseBodySize", mrs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>Allows passing the builder directly to From()/To() without calling Build().</summary>
    public static implicit operator string(As2Builder builder) => builder.Build();

    /// <inheritdoc />
    public override string ToString() => Build();
}
