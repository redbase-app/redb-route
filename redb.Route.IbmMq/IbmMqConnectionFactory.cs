using System.Collections;
using IBM.WMQ;
using redb.Route.Core;

namespace redb.Route.IbmMq;

/// <summary>
/// IBM MQ connection factory configuration. Standalone POCO — register in DI or reference by name.
/// <para>
/// Encapsulates all <see cref="MQQueueManager"/> connection properties:
/// host/port/channel, authentication, SSL/TLS, and tuning.
/// </para>
/// </summary>
public sealed class IbmMqConnectionFactory
{
    // ── Connection coordinates ──

    /// <summary>Queue manager hostname. Comma-separated for multi-instance failover. (default: localhost)</summary>
    public string Host { get; set; } = "localhost";

    /// <summary>MQ listener port. (default: 1414)</summary>
    public int Port { get; set; } = 1414;

    /// <summary>Server-connection channel. (default: DEV.APP.SVRCONN)</summary>
    public string Channel { get; set; } = "DEV.APP.SVRCONN";

    /// <summary>Queue manager name.</summary>
    public string QueueManager { get; set; } = "QM1";

    /// <summary>Authentication user.</summary>
    public string? User { get; set; }

    /// <summary>Authentication password.</summary>
    [Sensitive]
    public string? Password { get; set; }

    /// <summary>Client name for connection tracking.</summary>
    public string? ClientName { get; set; }

    // ── Transport ──

    /// <summary>Transport type: client (TCP), bindings (local), or managed. (default: managed client)</summary>
    public string TransportType { get; set; } = MQC.TRANSPORT_MQSERIES_MANAGED;

    // ── SSL/TLS ──

    /// <summary>SSL CipherSpec (e.g. TLS_RSA_WITH_AES_256_CBC_SHA256).</summary>
    public string? SslCipherSpec { get; set; }

    /// <summary>SSL certificate label in keystore.</summary>
    public string? SslCertLabel { get; set; }

    /// <summary>Distinguished Name pattern for peer validation.</summary>
    public string? SslPeerName { get; set; }

    /// <summary>Path to key repository (.kdb file, without extension).</summary>
    public string? SslKeyRepository { get; set; }

    /// <summary>Bytes before SSL secret key renegotiation. 0 = disabled.</summary>
    public int SslKeyResetCount { get; set; }

    // ── Request-reply ──

    /// <summary>
    /// Model queue of the temporary reply queue a request-reply producer opens when no <c>replyToQueue</c> is set; IBM
    /// MQ's <c>TEMPMODEL</c> (<c>temporaryModel</c> on its JMS connection factory, <c>XMSC.WMQ_TEMPORARY_MODEL</c> in XMS).
    /// The connecting user needs display, get, put and inquire on it. (default: SYSTEM.DEFAULT.MODEL.QUEUE)
    /// </summary>
    public string TemporaryModel { get; set; } = DefaultTemporaryModel;

    /// <summary>IBM MQ's default model queue, the default of <see cref="TemporaryModel"/>.</summary>
    public const string DefaultTemporaryModel = "SYSTEM.DEFAULT.MODEL.QUEUE";

    // ── Tuning ──

    /// <summary>CCSID for the connection. (default: 1208 = UTF-8)</summary>
    public int CCSID { get; set; } = 1208;

    /// <summary>
    /// Builds a <see cref="Hashtable"/> of MQ connection properties suitable for
    /// <see cref="MQQueueManager(string, Hashtable)"/> constructor.
    /// </summary>
    public Hashtable BuildConnectionProperties()
    {
        var props = new Hashtable
        {
            { MQC.TRANSPORT_PROPERTY, TransportType },
            { MQC.HOST_NAME_PROPERTY, Host },
            { MQC.PORT_PROPERTY, Port },
            { MQC.CHANNEL_PROPERTY, Channel },
            { MQC.CCSID_PROPERTY, CCSID },
        };

        if (!string.IsNullOrEmpty(User))
            props[MQC.USER_ID_PROPERTY] = User;

        if (!string.IsNullOrEmpty(Password))
            props[MQC.PASSWORD_PROPERTY] = Password;

        if (!string.IsNullOrEmpty(ClientName))
            props[MQC.APPNAME_PROPERTY] = ClientName;

        // SSL/TLS
        if (!string.IsNullOrEmpty(SslCipherSpec))
            props[MQC.SSL_CIPHER_SPEC_PROPERTY] = SslCipherSpec;

        // Bytes before the SSL secret key is renegotiated - a dead option until the options sweep.
        if (SslKeyResetCount > 0)
            props[MQC.SSL_RESET_COUNT_PROPERTY] = SslKeyResetCount;

        if (!string.IsNullOrEmpty(SslCertLabel))
            props[MQC.SSL_CERT_STORE_PROPERTY] = SslCertLabel;

        if (!string.IsNullOrEmpty(SslPeerName))
            props[MQC.SSL_PEER_NAME_PROPERTY] = SslPeerName;

        if (!string.IsNullOrEmpty(SslKeyRepository))
            MQEnvironment.SSLKeyRepository = SslKeyRepository;

        return props;
    }

    /// <summary>
    /// The connection an endpoint without <c>connectionFactory</c> describes on its URI: the inline options, with the
    /// managed client transport the inline form has always used.
    /// </summary>
    internal static IbmMqConnectionFactory FromOptions(IbmMqEndpointOptions options) => new()
    {
        Host = options.Host,
        Port = options.Port,
        Channel = options.Channel,
        QueueManager = options.QueueManager,
        User = options.User,
        Password = options.Password,
        ClientName = options.ClientId,
        TransportType = MQC.TRANSPORT_MQSERIES_MANAGED,
        SslCipherSpec = options.SslCipherSpec,
        SslCertLabel = options.SslCertLabel,
        SslPeerName = options.SslPeerName,
        SslKeyRepository = options.SslKeyRepository,
        SslKeyResetCount = options.SslKeyResetCount,
        TemporaryModel = options.TemporaryModel,
        CCSID = options.CCSID,
    };

    /// <summary>Opens an XMS connection (the event-driven consumer and the reply listener) to this queue manager.</summary>
    internal IBM.XMS.IConnection CreateXmsConnection()
    {
        var factory = IBM.XMS.XMSFactoryFactory.GetInstance(IBM.XMS.XMSC.CT_WMQ).CreateConnectionFactory();

        factory.SetStringProperty(IBM.XMS.XMSC.WMQ_HOST_NAME, Host);
        factory.SetIntProperty(IBM.XMS.XMSC.WMQ_PORT, Port);
        factory.SetStringProperty(IBM.XMS.XMSC.WMQ_CHANNEL, Channel);
        factory.SetStringProperty(IBM.XMS.XMSC.WMQ_QUEUE_MANAGER, QueueManager);
        factory.SetIntProperty(IBM.XMS.XMSC.WMQ_CONNECTION_MODE, IBM.XMS.XMSC.WMQ_CM_CLIENT);

        if (!string.IsNullOrEmpty(ClientName))
            factory.SetStringProperty(IBM.XMS.XMSC.CLIENT_ID, ClientName);

        if (!string.IsNullOrEmpty(SslCipherSpec))
            factory.SetStringProperty(IBM.XMS.XMSC.WMQ_SSL_CIPHER_SPEC, SslCipherSpec);

        // Bytes before the SSL secret key is renegotiated, the same contract as the MQ-classes connection.
        if (SslKeyResetCount > 0)
            factory.SetIntProperty(IBM.XMS.XMSC.WMQ_SSL_KEY_RESETCOUNT, SslKeyResetCount);

        // The model of the temporary queue the reply listener creates (CreateTemporaryQueue).
        factory.SetStringProperty(IBM.XMS.XMSC.WMQ_TEMPORARY_MODEL, TemporaryModel);

        return string.IsNullOrEmpty(User) ? factory.CreateConnection() : factory.CreateConnection(User, Password);
    }
}
