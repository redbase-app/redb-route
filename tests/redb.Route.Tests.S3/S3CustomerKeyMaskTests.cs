using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.S3;

namespace redb.Route.Tests.S3;

/// <summary>The customer encryption key of SSE-C is a secret: it is masked wherever the endpoint URI is shown.</summary>
public sealed class S3CustomerKeyMaskTests
{
    // A test value, not a key in use anywhere.
    private const string CustomerKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    [Fact]
    public void The_customer_key_is_masked_in_the_endpoint_uri()
    {
        var uri = EndpointUriParser.Parse(
            $"s3://bucket?accessKey=k&secretKey=s&serverSideEncryption=CustomerKey&customerKeyId={Uri.EscapeDataString(CustomerKey)}");
        new S3Component().CreateEndpoint(uri);

        EndpointUri.Sanitize(uri.NormalizedKey).Should().NotContain(CustomerKey).And.NotContain(Uri.EscapeDataString(CustomerKey));
    }
}
