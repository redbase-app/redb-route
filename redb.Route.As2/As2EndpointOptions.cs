using redb.Route.Abstractions;
using redb.Route.Http;
using redb.Route.Core;

namespace redb.Route.As2;

/// <summary>
/// Strongly-typed options for an AS2 endpoint, bound from URI query parameters by
/// <see cref="EndpointOptions.BindFromUri"/>. Secrets are marked <c>[Sensitive]</c> so they are
/// redacted in logs. A partner profile (certificates, IDs, algorithms) usually comes from a named
/// <see cref="As2ConnectionFactory"/> in the registry via <c>connectionFactory=name</c>. The agreement has one
/// source: with a factory named, the inline agreement options below are refused on the URI; without one, they are the
/// whole agreement (no certificates, so only for an agreement that neither signs nor encrypts). See
/// <c>docs/as2/02-DESIGN.md §3</c>.
/// </summary>
public sealed class As2EndpointOptions : EndpointOptions
{
    // ── Transport ────────────────────────────────────────────────────────────
    /// <summary>Bind address for the AS2 receive server (consumer). Default 0.0.0.0.</summary>
    public string Host { get; set; } = "0.0.0.0";

    /// <summary>Listen port for the AS2 receive server (consumer). Default 4080.</summary>
    public int Port { get; set; } = 4080;

    /// <summary>Partner endpoint URL the producer POSTs to. Reconstructed from the URI when absent.</summary>
    public string? PartnerUrl { get; set; }

    /// <summary>
    /// A registry reference (<c>#name</c>) to an <see cref="redb.Route.Abstractions.IHeaderFilterStrategy"/> that
    /// decides which headers this endpoint carries between the exchange and the HTTP headers of an AS2 message, in
    /// place of <see cref="As2HeaderFilterStrategy"/>.
    /// </summary>
    [RegistryReference(typeof(IHeaderFilterStrategy))]
    public string? HeaderFilterStrategy { get; set; }

    /// <summary>Use HTTPS/TLS. Set automatically when the URI scheme is <c>as2s</c>.</summary>
    public bool UseTls { get; set; }

    // ── Admission limit (HTTP_CONCURRENCY_LIMITS_PLAN) ──

    /// <summary>Default of <see cref="MaxConcurrentRequests"/>.</summary>
    public const int DefaultMaxConcurrentRequests = 32;

    /// <summary>Default of <see cref="RequestQueueLimit"/> while <see cref="MaxConcurrentRequests"/> limits.</summary>
    public const int DefaultRequestQueueLimit = 32;

    private int? _requestQueueLimit;

    /// <summary>
    /// Maximum concurrent executions of this receiver's pipeline. Default 32; 0 = unlimited.
    /// Overflow beyond the limit and <see cref="RequestQueueLimit"/> is shed with
    /// <see cref="RejectStatusCode"/> before any MIME/crypto work; AS2 partners retry on their
    /// own MDN timeouts, which makes early shedding cheaper than a saturated receiver.
    /// </summary>
    public int MaxConcurrentRequests { get; set; } = DefaultMaxConcurrentRequests;

    /// <summary>
    /// Requests over the limit that WAIT for a permit (FIFO); 0 = reject immediately. When not set: 32 while
    /// <see cref="MaxConcurrentRequests"/> limits, 0 when it is 0 (unlimited, nothing to wait for).
    /// </summary>
    public int RequestQueueLimit
    {
        get => _requestQueueLimit ?? (MaxConcurrentRequests > 0 ? DefaultRequestQueueLimit : 0);
        set => _requestQueueLimit = value;
    }

    /// <summary>
    /// Status code of a refused request: shed by the admission limit, or finding every asynchronous MDN slot taken
    /// (<see cref="AsyncMdnPoolSize"/>). Default 503 Service Unavailable: the receiver is busy, the partner resends.
    /// </summary>
    public int RejectStatusCode { get; set; } = 503;

    /// <summary>
    /// Value of the <c>Retry-After</c> header on a refused request; 0 = do not send it. Default 30: an AS2 resend
    /// carries the whole message again, so the partner is told to wait long enough for the load to pass.
    /// </summary>
    public int RetryAfterSeconds { get; set; } = 30;

    /// <summary>
    /// Receive side: how many asynchronous MDNs the receiver handles at once. A message that asks for one takes a slot
    /// when it is admitted, before any work, and keeps it until its receipt is posted (retries included); with every
    /// slot taken it is refused with <see cref="RejectStatusCode"/> and <see cref="RetryAfterSeconds"/>. Default 20.
    /// </summary>
    public int AsyncMdnPoolSize { get; set; } = 20;

    /// <summary>
    /// Receive side: how many times an asynchronous MDN is posted before the receiver gives up on it (1 = no retry).
    /// A post is tried again after a connection failure, a timeout, 408, 429 or a 5xx answer, not after another 4xx.
    /// Default 3.
    /// </summary>
    public int AsyncMdnAttempts { get; set; } = 3;

    /// <summary>
    /// Receive side: milliseconds before the first retry of an asynchronous MDN, doubled for each one after it.
    /// Default 5000.
    /// </summary>
    public int AsyncMdnRetryDelay { get; set; } = 5000;

    /// <summary>
    /// PFX certificate the receive server presents to the trading partner. This is the TLS server
    /// certificate, a different thing from <see cref="As2ConnectionFactory.OurCertificate"/>, which
    /// signs and decrypts the S/MIME payload. May be left unset when the host carries a default
    /// (<c>AddRedbRouteHttpHosting(o =&gt; o.Tls.DefaultCertificatePath = ...)</c>); a receive
    /// endpoint with TLS and no certificate in either place refuses to bind.
    /// </summary>
    public string? SslCertPath { get; set; }

    /// <summary>Password for <see cref="SslCertPath"/>.</summary>
    [Sensitive]
    public string? SslCertPassword { get; set; }

    /// <summary>
    /// Timeout in milliseconds of an outgoing POST: the message on a send, the asynchronous MDN on a receive.
    /// Default 30000.
    /// </summary>
    public int Timeout { get; set; } = 30000;

    /// <summary>Default of <see cref="MaxRequestBodySize"/>: 100 MB, as the AS4 receiver.</summary>
    public const long DefaultMaxRequestBodySize = 100L * 1024 * 1024;

    /// <summary>Default of <see cref="MaxResponseBodySize"/>: 4 MB, ample for an MDN.</summary>
    public const long DefaultMaxResponseBodySize = 4L * 1024 * 1024;

    /// <summary>
    /// Receive side (messages and MDNs): the largest request body accepted, in bytes; a larger one is answered 413
    /// before it is read. The received message is processed in memory (body, decrypted content and payload), so this
    /// also bounds the memory one request takes. Default <see cref="DefaultMaxRequestBodySize"/>.
    /// </summary>
    public long MaxRequestBodySize { get; set; } = DefaultMaxRequestBodySize;

    /// <summary>
    /// Receive side: the most bytes a compressed message (RFC 3274) may inflate to. A few kilobytes of compressed data
    /// can inflate to gigabytes, and the inflated payload is spooled and, without <see cref="StreamBody"/>, held in
    /// memory; past this limit the inflating stops and the message is refused with <c>decompression-failed</c>. Unset
    /// (default): <see cref="MaxRequestBodySize"/>, so the payload a request hands over is bounded as its body is.
    /// </summary>
    public long? MaxDecompressedSize { get; set; }

    /// <summary>The bound of a decompressed payload: <see cref="MaxDecompressedSize"/>, else <see cref="MaxRequestBodySize"/>.</summary>
    internal long DecompressedLimit => MaxDecompressedSize ?? MaxRequestBodySize;

    /// <summary>
    /// Send side: the largest response body read, in bytes (the synchronous MDN). A larger one (a proxy's error page,
    /// say) fails the send without being read. Default <see cref="DefaultMaxResponseBodySize"/>.
    /// </summary>
    public long MaxResponseBodySize { get; set; } = DefaultMaxResponseBodySize;

    // ── Partner binding ──────────────────────────────────────────────────────
    /// <summary>Name of an <see cref="As2ConnectionFactory"/> registered in the route context.</summary>
    [RegistryReference(typeof(As2ConnectionFactory))]
    public string? ConnectionFactory { get; set; }

    /// <summary>
    /// Receive side: name of an <c>IIdempotentRepository</c> registered with <c>context.AddIdempotentRepository(name, repo)</c>
    /// (the contract of the IdempotentConsumer EIP and of the AS4 and S3 receivers). It remembers received
    /// <c>Message-ID</c>s: a message received again is answered with a positive MDN carrying
    /// <c>processed/warning: duplicate-document</c> and not delivered twice. The id is claimed after the message
    /// authenticated and released when the route fails, so the partner's resend is then delivered. Unset (default):
    /// every copy is delivered. Which store it is (memory, redb, SQL) decides whether it survives a restart and works
    /// across nodes; give the endpoint one of its own.
    /// </summary>
    [RegistryReference(typeof(IIdempotentRepository))]
    public string? IdempotentRepository { get; set; }

    /// <summary>
    /// Receive side, with <see cref="IdempotentRepository"/>: milliseconds after which a claim of a <c>Message-ID</c> that
    /// was never confirmed is taken to be left by a stopped node and taken over, so its message is processed. A younger
    /// one means the message is still in a route: a copy that arrives meanwhile is refused with
    /// <see cref="RejectStatusCode"/> and <see cref="RetryAfterSeconds"/>, not answered as a duplicate. Takes effect with a
    /// repository that keeps the confirmed state (the redb, SQL and in-memory ones do). Default 600000 (10 minutes).
    /// </summary>
    public int InFlightClaimTimeout { get; set; } = 600_000;

    /// <summary>
    /// Receive side: if true, the exchange body is a <c>Stream</c> (the spooled payload) instead of a byte array, as
    /// <c>streamBody</c> does for the AS4, File, SFTP and S3 consumers; <c>Exchange.DisposeAsync()</c> closes it. Either way
    /// the connector spools the request and each decrypted and decompressed stage to a temporary file past the core
    /// stream-cache threshold, instead of holding them in memory, and hands the payload over only after it is decrypted,
    /// verified and decompressed. Default false.
    /// </summary>
    public bool StreamBody { get; set; }

    /// <summary>What a receive endpoint accepts: business messages (default) or async MDN receipts.</summary>
    public As2ReceiveMode Mode { get; set; } = As2ReceiveMode.Message;

    // ── Agreement (inline; refused when a connection factory is named) ───────
    /// <summary>Sign outgoing / expect signed incoming (S/MIME). Default true.</summary>
    public bool Sign { get; set; } = true;

    /// <summary>Encrypt outgoing / expect encrypted incoming (S/MIME). Default true.</summary>
    public bool Encrypt { get; set; } = true;

    /// <summary>Compress the payload (RFC 3274). Default false.</summary>
    public bool Compress { get; set; }

    /// <summary>Signature digest algorithm (<c>sha-256</c>, <c>sha-384</c>, ...). Default sha-256.</summary>
    public string SignAlg { get; set; } = "sha-256";

    /// <summary>Encryption algorithm (<c>aes-128-cbc</c>, <c>aes-256-cbc</c>, ...). Default aes-128-cbc.</summary>
    public string EncryptAlg { get; set; } = "aes-128-cbc";

    /// <summary>MDN mode: <see cref="As2MdnMode.Sync"/>, <see cref="As2MdnMode.Async"/> or <see cref="As2MdnMode.None"/>.</summary>
    public As2MdnMode MdnMode { get; set; } = As2MdnMode.Sync;

    /// <summary>Request/produce a signed MDN. Default true.</summary>
    public bool SignedMdn { get; set; } = true;

    /// <summary>Hard-fail a send on an unacceptable MDN (negative / MIC mismatch / missing required signature).</summary>
    public bool RequireValidMdn { get; set; }

    /// <summary>URL the partner posts asynchronous MDNs to (our receiver). Required for async MDN.</summary>
    public string? AsyncMdnUrl { get; set; }

    /// <summary>
    /// Receive side: comma-separated hosts an asynchronous MDN may be posted to (see
    /// <see cref="As2ConnectionFactory.AsyncMdnAllowedHosts"/>). Required for a receive endpoint whose MDN mode is async.
    /// </summary>
    public string? AsyncMdnAllowedHosts { get; set; }

    // ── Identity ─────────────────────────────────────────────────────────────
    /// <summary>Our AS2 identifier (<c>AS2-From</c> on send, expected <c>AS2-To</c> on receive).</summary>
    public string? As2From { get; set; }

    /// <summary>Partner AS2 identifier (<c>AS2-To</c> on send, expected <c>AS2-From</c> on receive).</summary>
    public string? As2To { get; set; }

    /// <summary>Permits the legacy algorithms <c>sha-1</c> and <c>3des</c> (see <see cref="As2ConnectionFactory.AllowLegacyAlgorithms"/>).</summary>
    public bool AllowLegacyAlgorithms { get; set; }

    /// <inheritdoc />
    public override void Validate()
    {
        if (Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "AS2 port must be between 1 and 65535.");
        if (Timeout < 0)
            throw new ArgumentOutOfRangeException(nameof(Timeout), Timeout, "AS2 timeout must be non-negative.");
        if (MaxRequestBodySize <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxRequestBodySize), MaxRequestBodySize, "AS2 maxRequestBodySize must be positive.");
        if (InFlightClaimTimeout < 1)
            throw new ArgumentOutOfRangeException(nameof(InFlightClaimTimeout), InFlightClaimTimeout, "AS2 inFlightClaimTimeout must be positive.");
        if (AsyncMdnPoolSize < 1)
            throw new ArgumentOutOfRangeException(nameof(AsyncMdnPoolSize), AsyncMdnPoolSize, "AS2 asyncMdnPoolSize must be at least 1.");
        if (AsyncMdnAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(AsyncMdnAttempts), AsyncMdnAttempts, "AS2 asyncMdnAttempts must be at least 1.");
        if (AsyncMdnRetryDelay < 0)
            throw new ArgumentOutOfRangeException(nameof(AsyncMdnRetryDelay), AsyncMdnRetryDelay, "AS2 asyncMdnRetryDelay must be non-negative.");
        if (MaxDecompressedSize is <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxDecompressedSize), MaxDecompressedSize, "AS2 maxDecompressedSize must be positive.");
        if (MaxResponseBodySize <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxResponseBodySize), MaxResponseBodySize, "AS2 maxResponseBodySize must be positive.");
        ConcurrencyLimitOptions.ValidateShape(MaxConcurrentRequests, RequestQueueLimit, RejectStatusCode, RetryAfterSeconds);
        if (MdnMode == As2MdnMode.Async && string.IsNullOrEmpty(AsyncMdnUrl) && string.IsNullOrEmpty(ConnectionFactory))
            throw new ArgumentException("Async MDN requires 'asyncMdnUrl' or a 'connectionFactory' that provides it.");
        if (Sign && !Crypto.As2CryptoEngine.IsSupportedDigest(SignAlg))
            throw new ArgumentException($"Unsupported AS2 signature algorithm '{SignAlg}'. Supported: sha-1, sha-256, sha-384, sha-512.");
        if (Encrypt && !Crypto.As2CryptoEngine.IsSupportedEncryption(EncryptAlg))
            throw new ArgumentException($"Unsupported AS2 encryption algorithm '{EncryptAlg}'. Supported: aes-128-cbc, aes-192-cbc, aes-256-cbc, 3des.");
        if (!AllowLegacyAlgorithms && (As2Profile.IsLegacy(SignAlg) || (Encrypt && As2Profile.IsLegacy(EncryptAlg))))
            throw new ArgumentException(
                $"AS2 algorithm '{(As2Profile.IsLegacy(SignAlg) ? SignAlg : EncryptAlg)}' is legacy (sha-1, 3des); set allowLegacyAlgorithms=true only if the partner requires it.");
    }

    /// <inheritdoc />
    protected override string? UnknownParameterHint(string name) =>
        string.Equals(name, "certPassword", StringComparison.OrdinalIgnoreCase)
            ? "The S/MIME certificates and their passwords belong on the As2ConnectionFactory the endpoint names (connectionFactory=...), not in the URI; the TLS certificate is sslCertPath/sslCertPassword."
            : null;
}
