using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Soap;
using redb.Route.Tests.Shared;
using SoapDsl = redb.Route.Soap.Fluent.Soap;

namespace redb.Route.Tests.Soap;

/// <summary>
/// A body stream that allows only asynchronous reads (Kestrel's request body) is read asynchronously by the SOAP
/// producer before it builds the envelope; a synchronous read of it would be refused.
/// </summary>
public sealed class SoapAsyncOnlyBodyTests
{
    [Fact]
    public async Task An_async_only_stream_body_is_sent_as_the_payload()
    {
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        string? received = null;

        await using var ctx = new RouteContext();
        ctx.AddComponent(new SoapComponent());
        ctx.AddRoutes(r =>
        {
            r.From(SoapDsl.Listen("/svc").Host("127.0.0.1").Port(port))
                .Process(e =>
                {
                    received = e.In.Body!.ToString();
                    e.In.Body = "<Reply xmlns=\"urn:test\"><status>ok</status></Reply>";
                });
            r.From("direct://call")
                .To(SoapDsl.Call($"http://127.0.0.1:{port}/svc").Operation("Ping"));
        });

        await ctx.Start();
        var producer = ctx.GetEndpoint("direct://call").CreateProducer();
        await producer.Start();

        var stream = new AsyncOnlyStream("<Ping xmlns=\"urn:test\"><n>3</n></Ping>");
        var exchange = new Exchange(new Message(stream));
        await producer.Process(exchange);

        received.Should().Contain("Ping").And.Contain("3");
        exchange.Out.Should().NotBeNull();
        exchange.Out!.Body!.ToString().Should().Contain("Reply").And.Contain("ok");
        exchange.In.Body.Should().BeOfType<byte[]>();
    }
}
