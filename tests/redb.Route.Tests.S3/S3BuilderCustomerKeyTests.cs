using redb.Route.Core;
using redb.Route.Processors;
using redb.Route.S3;

namespace redb.Route.Tests.S3;

/// <summary><c>UseCustomerEncryption</c> of the builder makes an endpoint that starts.</summary>
public sealed class S3BuilderCustomerKeyTests
{
    // A test value, not a key in use anywhere.
    private const string CustomerKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    [Fact]
    public void The_builder_for_a_customer_key_makes_an_endpoint_that_starts()
    {
        string uri = global::redb.Route.S3.S3.Bucket("bucket").AccessKey("k").SecretKey("s")
            .UseCustomerEncryption("AES256", CustomerKey, "TnRx3fZpD8HC7aX7gZ0P1w==");

        var endpoint = (S3Endpoint)new S3Component().CreateEndpoint(EndpointUriParser.Parse(uri));

        endpoint.Invoking(e => e.CreateProducer()).Should().NotThrow();
        endpoint.Invoking(e => e.CreateConsumer(new DelegateProcessor((_, _) => Task.CompletedTask))).Should().NotThrow();
    }

    [Fact]
    public void An_algorithm_S3_does_not_have_is_refused_by_the_builder()
    {
        var act = () => global::redb.Route.S3.S3.Bucket("bucket").UseCustomerEncryption("AES128", CustomerKey);

        act.Should().Throw<ArgumentException>().WithMessage("*AES256*");
    }
}
