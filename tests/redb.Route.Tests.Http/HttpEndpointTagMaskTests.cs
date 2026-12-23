using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Http;
using redb.Route.Tests.Telemetry;

namespace redb.Route.Tests.Http;

/// <summary>
/// The <c>redb.route.endpoint</c> tag of a producer span keeps the form of the masked endpoint key and masks a secret
/// that holds '&amp;' and '=' whole.
/// </summary>
public sealed class HttpEndpointTagMaskTests : IAsyncLifetime
{
    private WebApplication? _server;
    private readonly int _port = global::redb.Route.Tests.Shared.TestPorts.Next();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, _port));
        builder.Logging.ClearProviders();
        _server = builder.Build();
        _server.Map("/{**catch}", static async ctx => await ctx.Response.WriteAsync("ok"));
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync();
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_endpoint_tag_masks_a_secret_holding_an_ampersand_and_an_equals_sign()
    {
        using var probe = RouteTelemetryProbe.ForEndpointContaining($":{_port}/");
        var uri = EndpointUriParser.Parse($"http://localhost:{_port}/tag?username=u&password=s3c%26ret%3Dx");
        var endpoint = (HttpEndpoint)new HttpComponent().CreateEndpoint(uri);
        var producer = new HttpProducer(endpoint, endpoint.EndpointOptions);
        await producer.Start();
        try
        {
            await producer.Process(new Exchange(new Message(null)));
        }
        finally
        {
            await producer.Stop();
        }

        var tag = (string?)probe.Activities.Single().GetTagItem("redb.route.endpoint");
        tag.Should().Be($"http://localhost:{_port}/tag?password=****&username=u");
        tag.Should().NotContain("s3c").And.NotContain("ret");
    }
}
