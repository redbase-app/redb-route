using redb.Route.Core;

namespace redb.Route.Tcp;

/// <summary>
/// Options for the TCP endpoint. Shared by both producer and consumer.
/// Use URI parameters to configure: tcp:host:port?textLine=true&amp;delimiter=\n
/// </summary>
public class TcpEndpointOptions : EndpointOptions
{
    // ── Connection ──────────────────────────────────────

    /// <summary>Remote host (producer) or bind host (consumer). Parsed from URI path.</summary>
    public string Host { get; set; } = "0.0.0.0";

    /// <summary>Remote port (producer) or bind port (consumer). Parsed from URI path.</summary>
    public int Port { get; set; }

    // ── Framing ─────────────────────────────────────────

    /// <summary>Message framing mode. Default: Raw.</summary>
    public TcpFraming Framing { get; set; } = TcpFraming.Raw;

    /// <summary>
    /// Shortcut: set to true to use TextLine framing.
    /// Equivalent to Framing=TextLine. Default: false.
    /// </summary>
    public bool TextLine { get; set; }

    /// <summary>
    /// Shortcut: set to true to use LengthPrefixed framing.
    /// Equivalent to Framing=LengthPrefixed. Default: false.
    /// </summary>
    public bool LengthPrefixed { get; set; }

    /// <summary>
    /// Delimiter for TextLine framing. Default: "\n".
    /// Supports common escape sequences: \n, \r\n, \r.
    /// </summary>
    public string Delimiter { get; set; } = "\n";

    /// <summary>Text encoding name for TextLine framing and string body conversion. Default: utf-8.</summary>
    public string Encoding { get; set; } = "utf-8";

    /// <summary>The default of <see cref="MaxFrameSize"/>: 32 MB.</summary>
    public const int DefaultMaxFrameSize = 32 * 1024 * 1024;

    /// <summary>
    /// The largest LengthPrefixed frame in bytes, for the consumer's reads and for the reply a producer reads. A frame
    /// whose header names more closes the connection, and the log line names this option. Default 32 MB; 0 removes
    /// the limit. The memory a frame takes grows with the bytes that arrive, not with the length its header names.
    /// </summary>
    public int MaxFrameSize { get; set; } = DefaultMaxFrameSize;

    /// <summary>The default of <see cref="MaxLineLength"/>: 1 MB.</summary>
    public const int DefaultMaxLineLength = 1024 * 1024;

    /// <summary>
    /// The longest TextLine line in bytes, without its delimiter, for the consumer's reads and for the reply a producer
    /// reads. Once that many bytes came without a delimiter the connection is closed, and the log line names this
    /// option. Default 1 MB; 0 removes the limit.
    /// </summary>
    public int MaxLineLength { get; set; } = DefaultMaxLineLength;

    // ── Socket options ──────────────────────────────────

    /// <summary>TCP keep-alive. Default: true.</summary>
    public bool KeepAlive { get; set; } = true;

    /// <summary>Disable Nagle's algorithm for low-latency. Default: true.</summary>
    public bool NoDelay { get; set; } = true;

    /// <summary>
    /// Socket receive buffer (SO_RCVBUF) in bytes. Default 0: the system sizes the buffer and grows it with the
    /// traffic. A fixed size switches that tuning off on Linux; 8192 there, on loopback, let a 64 KiB frame through
    /// in about three seconds, because the window stayed below one segment. The Raw and TextLine reads use the same
    /// value as their chunk size, or <see cref="DefaultReadChunkSize"/> when it is 0.
    /// </summary>
    public int ReceiveBufferSize { get; set; }

    /// <summary>Socket send buffer (SO_SNDBUF) in bytes. Default 0: the system sizes the buffer.</summary>
    public int SendBufferSize { get; set; }

    /// <summary>The chunk size of a Raw or TextLine read when <see cref="ReceiveBufferSize"/> is 0.</summary>
    public const int DefaultReadChunkSize = 8192;

    /// <summary>The chunk size the Raw and TextLine reads use.</summary>
    internal int ReadChunkSize => ReceiveBufferSize > 0 ? ReceiveBufferSize : DefaultReadChunkSize;

    /// <summary>Applies the buffer sizes that were set; a 0 leaves the system's own size in place.</summary>
    internal void ApplyBufferSizes(System.Net.Sockets.TcpClient client)
    {
        if (ReceiveBufferSize > 0)
            client.ReceiveBufferSize = ReceiveBufferSize;
        if (SendBufferSize > 0)
            client.SendBufferSize = SendBufferSize;
    }

    // ── Producer (client) ───────────────────────────────

    /// <summary>Connect timeout in milliseconds. Default: 10000 (10s). 0 = infinite.</summary>
    public int ConnectTimeout { get; set; } = 10_000;

    /// <summary>Auto-reconnect on disconnect. Default: false.</summary>
    public bool Reconnect { get; set; }

    /// <summary>Interval between reconnect attempts in milliseconds. Default: 5000.</summary>
    public int ReconnectInterval { get; set; } = 5_000;

    /// <summary>Maximum reconnect attempts. 0 = unlimited. Default: 0.</summary>
    public int MaxReconnectAttempts { get; set; }

    // ── Consumer (server) ───────────────────────────────

    /// <summary>Listen backlog for the TCP server. Default: 128.</summary>
    public int Backlog { get; set; } = 128;

    /// <summary>Maximum concurrent client connections. 0 = unlimited. Default: 0.</summary>
    public int MaxConnections { get; set; }

    /// <summary>
    /// If true, the consumer returns the exchange Out body as the TCP response (InOut pattern).
    /// If false, processes the message without responding (InOnly). Default: false.
    /// </summary>
    public bool InOut { get; set; }

    // ── TLS ─────────────────────────────────────────────

    /// <summary>Enable TLS encryption. Default: false.</summary>
    public bool Ssl { get; set; }

    /// <summary>Path to PFX certificate file for TLS (consumer). Required when ssl=true for consumer.</summary>
    public string? SslCertPath { get; set; }

    /// <summary>Password for the PFX certificate.</summary>
    [Sensitive]
    public string? SslCertPassword { get; set; }

    /// <summary>
    /// Named <see cref="TcpConnectionFactory"/> from the route registry. Lets the TLS certificate
    /// password live in the registry instead of the endpoint URI, so it never reaches logs
    /// or dashboards.
    /// </summary>
    [RegistryReference(typeof(TcpConnectionFactory))]
    public string? ConnectionFactory { get; set; }

    /// <summary>
    /// Target host name for TLS server certificate validation (producer).
    /// If not set, uses the Host value.
    /// </summary>
    public string? SslTargetHost { get; set; }

    /// <summary>
    /// Producer only: accept any server certificate, including a self-signed one. Off by default
    /// and never implied by another option — a staging server behind a self-signed certificate is
    /// a real need, but switching validation off has to be a decision someone wrote down.
    /// </summary>
    public bool TrustAllCertificates { get; set; }

    /// <summary>
    /// Producer only: PFX client certificate presented to a server that requires mTLS. Distinct
    /// from <see cref="SslCertPath"/>, which is the certificate a consumer serves; naming follows
    /// the gRPC connector's <c>clientCertPath</c>.
    /// </summary>
    public string? ClientCertPath { get; set; }

    /// <summary>Password for <see cref="ClientCertPath"/>.</summary>
    [Sensitive]
    public string? ClientCertPassword { get; set; }

    /// <inheritdoc />
    public override void Validate()
    {
        if (Port is < 0 or > 65535)
            throw new ArgumentException("Port must be between 0 and 65535.");

        if (ReceiveBufferSize < 0)
            throw new ArgumentException("ReceiveBufferSize must be >= 0 (0: the system's own size).");

        if (SendBufferSize < 0)
            throw new ArgumentException("SendBufferSize must be >= 0 (0: the system's own size).");

        if (ConnectTimeout < 0)
            throw new ArgumentException("ConnectTimeout must be >= 0.");

        if (ReconnectInterval <= 0)
            throw new ArgumentException("ReconnectInterval must be > 0.");

        if (MaxReconnectAttempts < 0)
            throw new ArgumentException("MaxReconnectAttempts must be >= 0.");

        if (Backlog <= 0)
            throw new ArgumentException("Backlog must be > 0.");

        if (MaxConnections < 0)
            throw new ArgumentException("MaxConnections must be >= 0.");
        if (MaxFrameSize < 0)
            throw new ArgumentException("maxFrameSize must be >= 0 (0: no limit).");
        if (MaxLineLength < 0)
            throw new ArgumentException("maxLineLength must be >= 0 (0: no limit).");

        // Resolve framing shortcuts
        if (TextLine) Framing = TcpFraming.TextLine;
        if (LengthPrefixed) Framing = TcpFraming.LengthPrefixed;

        if (TextLine && LengthPrefixed)
            throw new ArgumentException("Cannot enable both TextLine and LengthPrefixed framing.");
    }
}
