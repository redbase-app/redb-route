using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.Runtime;
using redb.Route.Abstractions;
using redb.Route.Core;

namespace redb.Route.Sqs;

/// <summary>
/// Shared AWS client plumbing for the SQS and SNS endpoints: credential resolution and the common
/// <see cref="ClientConfig"/> settings (region vs explicit service URL, timeouts, retries, proxy).
/// Mirrors <c>redb.Route.S3</c> so behaviour is identical across the AWS connectors.
/// </summary>
internal static class AwsClientSupport
{
    /// <summary>
    /// The region and service URL a built client talks to, for the "client created" log: read from the client's own
    /// configuration, so a connection factory's values show, not the endpoint's defaults.
    /// </summary>
    internal static (string Region, string ServiceUrl) Target(IClientConfig config) => (
        config.RegionEndpoint?.SystemName ?? (string.IsNullOrEmpty(config.AuthenticationRegion) ? "(default)" : config.AuthenticationRegion),
        string.IsNullOrEmpty(config.ServiceURL) ? "(default)" : redb.Route.Abstractions.EndpointUri.Sanitize(config.ServiceURL));

    /// <summary>
    /// Resolves AWS credentials with the same precedence as the S3 connector:
    /// default provider chain → named profile → static session token → static access/secret keys.
    /// </summary>
    public static AWSCredentials ResolveCredentials(AwsEndpointOptions o)
    {
        if (o.UseDefaultCredentialsProvider)
            // SDK v4: the non-deprecated default-chain resolver (env -> profile -> IMDS etc.)
            return Amazon.Runtime.Credentials.DefaultAWSCredentialsIdentityResolver.GetCredentials();

        if (!string.IsNullOrEmpty(o.ProfileName))
        {
            var chain = new Amazon.Runtime.CredentialManagement.CredentialProfileStoreChain();
            if (chain.TryGetAWSCredentials(o.ProfileName, out var profileCreds))
                return profileCreds;
            throw new InvalidOperationException($"AWS profile '{o.ProfileName}' not found.");
        }

        if (!string.IsNullOrEmpty(o.SessionToken))
            return new SessionAWSCredentials(o.AccessKey, o.SecretKey, o.SessionToken);

        return new BasicAWSCredentials(o.AccessKey, o.SecretKey);
    }

    /// <summary>
    /// Applies region / explicit service URL, timeout, retry and proxy settings onto an AWS service
    /// config. <c>ServiceUrl</c> and <c>RegionEndpoint</c> are mutually exclusive — an explicit URL
    /// (LocalStack / ElasticMQ) wins and the region is kept only for request signing.
    /// </summary>
    public static void ApplyCommonConfig(ClientConfig config, AwsEndpointOptions o)
    {
        config.Timeout = TimeSpan.FromMilliseconds(o.ConnectionTimeout);
        config.MaxErrorRetry = o.RetryCount;

        if (!string.IsNullOrEmpty(o.ServiceUrl))
        {
            config.ServiceURL = o.ServiceUrl;
            config.AuthenticationRegion = o.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(o.Region);
        }

        if (!string.IsNullOrEmpty(o.ProxyHost) && o.ProxyPort > 0)
        {
            config.ProxyHost = o.ProxyHost;
            config.ProxyPort = o.ProxyPort;
        }
    }

    /// <summary>
    /// Maps an exchange header to the message-attribute name a producer should send, or <c>null</c> to
    /// skip it. User headers pass through unchanged; a received SQS attribute (re-exposed under
    /// <c>redbSqs.attr.</c>) is forwarded with the prefix stripped (so sqs→sqs/sns bridges preserve
    /// attributes); framework headers (<c>redbSqs.*</c> / <c>redbSns.*</c>) are dropped.
    /// </summary>
    /// <summary>The most message attributes SQS and SNS accept on one message.</summary>
    public const int MaxMessageAttributes = 10;

    /// <summary>
    /// Fails the send when the message carries more attributes than SQS/SNS accept, naming how many came from the
    /// exchange headers and how many from the trace context, instead of letting the service refuse it with a bare count.
    /// Nothing is dropped to make it fit: which attribute to lose is not the connector's call.
    /// </summary>
    /// <param name="total">Attributes on the message, trace context included.</param>
    /// <param name="fromHeaders">Attributes mapped from the exchange headers.</param>
    /// <param name="producer">The producer, for the message.</param>
    public static void EnsureAttributeLimit(int total, int fromHeaders, string producer)
    {
        if (total <= MaxMessageAttributes)
            return;
        throw new InvalidOperationException(
            $"'{producer}' would send {total} message attributes, at most {MaxMessageAttributes} are accepted: " +
            $"{fromHeaders} from the exchange headers and {total - fromHeaders} for the trace context " +
            "(traceparent, tracestate, baggage). Nothing was sent. Remove the headers the next hop does not need " +
            "before this step (.RemoveHeaders(...)).");
    }

    public static string? MapHeaderToAttributeName(string key)
    {
        if (key.StartsWith(SqsHeaders.MessageAttributePrefix, StringComparison.Ordinal))
            return key[SqsHeaders.MessageAttributePrefix.Length..];
        if (SqsHeaders.IsSqsHeader(key) || SnsHeaders.IsSnsHeader(key))
            return null;
        return key;
    }

    /// <summary>The text payload of the body, a forward-only stream read asynchronously first.</summary>
    public static async Task<string> ReadTextBodyAsync(IExchange exchange, CancellationToken ct)
    {
        await ForwardOnlyBody.BufferAsync(exchange, ct).ConfigureAwait(false);
        return ResolveTextBody(exchange.In.Body);
    }

    /// <summary>
    /// Coerces an exchange body to the text payload SQS/SNS carry: strings pass through, <c>byte[]</c>
    /// is decoded as UTF-8, everything else is JSON-serialized.
    /// </summary>
    public static string ResolveTextBody(object? body) => body switch
    {
        null => "",
        string s => s,
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => JsonSerializer.Serialize(body),
    };
}
