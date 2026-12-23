using System.Net;
using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Expressions;
using redb.Route.Http;

namespace redb.Route.Tests.Http;

/// <summary>
/// <c>streamRequest=true</c> hands the route Kestrel's request body, which allows no synchronous reads. A step that read
/// such a body to keep it readable (an XSD check, a claim check, JsonPath) read it synchronously, and Kestrel refused:
/// "Synchronous operations are disallowed". Each case posts a document to a real Kestrel and replies with the body the
/// route has after the step; the reply is the document.
/// </summary>
[Collection("HttpServer")]
public sealed class HttpStreamedRequestReadTests : IAsyncLifetime
{
    private const string Xsd =
        """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="order"><xs:complexType><xs:sequence>
            <xs:element name="name" type="xs:string"/>
          </xs:sequence></xs:complexType></xs:element>
        </xs:schema>
        """;

    private const string Xml = "<order><name>Café</name></order>";
    private const string Json = """{"name":"Café"}""";

    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private int _port;
    private RouteContext _ctx = null!;
    private SharedHttpServerManager _servers = null!;

    public async Task InitializeAsync()
    {
        _port = global::redb.Route.Tests.Shared.TestPorts.Next();
        _servers = new SharedHttpServerManager();
        _ctx = new RouteContext();
        _ctx.AddComponent(new HttpComponent { ServerManager = _servers });
        var port = _port;
        string Listen(string path) => $"http://127.0.0.1:{port}/{path}?inOut=true&methods=POST&streamRequest=true";

        _ctx.AddRoutes(r => Reply(r.From(Listen("xsd")).ValidateXsd(Xsd)));
        _ctx.AddRoutes(r => Reply(r.From(Listen("jsonpath")).SetHeader("name", new JsonPathExpression("$.name"))));
        _ctx.AddRoutes(r => Reply(r.From(Listen("claim"))
            .ClaimCheck(ClaimCheckOperation.Set, "doc")
            .ClaimCheck(ClaimCheckOperation.GetAndRemove, "doc")));
        _ctx.AddRoutes(r => r.From(Listen("headers-only"))
            .Validate(new redb.Route.Validation.PredicateValidator(e => e.In.Headers.ContainsKey("Content-Type"), "no content type"))
            .Process(e => e.In.Body = e.In.Body is Stream ? "stream" : e.In.Body?.GetType().Name ?? "null"));
        await _ctx.Start();
    }

    // The reply is the body as the route has it after the step, as text.
    private static void Reply(IRouteDefinition route) => route.Process(e => e.In.Body = e.In.Body switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        var other => other is null ? "" : BodyText.Of(other),
    });

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _ctx.DisposeAsync();
        await _servers.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string Body)> Post(string path, string body, string contentType)
    {
        using var response = await _client.PostAsync($"http://127.0.0.1:{_port}/{path}", new StringContent(body, Encoding.UTF8, contentType));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_XSD_check_reads_a_streamed_request()
    {
        var (status, body) = await Post("xsd", Xml, "application/xml");

        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().Be(Xml);
    }

    [Fact]
    public async Task JsonPath_reads_a_streamed_request()
    {
        var (status, body) = await Post("jsonpath", Json, "application/json");

        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().Be(Json);
    }

    [Fact]
    public async Task A_claim_check_stores_a_streamed_request()
    {
        var (status, body) = await Post("claim", Json, "application/json");

        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().Be(Json);
    }

    [Fact]
    public async Task A_validator_that_reads_no_body_leaves_the_request_stream()
    {
        var (status, body) = await Post("headers-only", Json, "application/json");

        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().Be("stream", "the body stays the request stream: nothing read it");
    }
}
