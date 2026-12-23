using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Processors;
using redb.Route.Tests.Shared;
using redb.Route.Validation;

namespace redb.Route.Tests.Validation;

/// <summary>
/// A body stream that refuses synchronous reads (Kestrel's request body) reaches the asynchronous steps that read the
/// body: the XSD and JSON Schema checks and the claim check read it asynchronously and keep its bytes as the body. A
/// validator that does not read the body leaves the stream as it is.
/// </summary>
public sealed class AsyncOnlyBodyTests
{
    private const string Xsd =
        """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="order"><xs:complexType><xs:sequence>
            <xs:element name="name" type="xs:string"/>
          </xs:sequence></xs:complexType></xs:element>
        </xs:schema>
        """;

    private const string Schema = """{"type":"object","required":["name"],"properties":{"name":{"type":"string"}}}""";
    private const string Xml = "<order><name>Café</name></order>";
    private const string Json = """{"name":"Café"}""";

    [Fact]
    public async Task The_XSD_check_reads_the_stream_asynchronously()
    {
        var stream = new AsyncOnlyStream(Xml);
        var exchange = new Exchange(new Message(stream));

        await new ValidateProcessor(new XsdValidator(Xsd)).Process(exchange);

        exchange.In.Body.Should().BeOfType<byte[]>().Which.Should().Equal(Encoding.UTF8.GetBytes(Xml));
        stream.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task The_JSON_Schema_check_reads_the_stream_asynchronously()
    {
        var exchange = new Exchange(new Message(new AsyncOnlyStream(Json)));

        await new ValidateProcessor(new JsonSchemaValidator(Schema)).Process(exchange);

        exchange.In.Body.Should().BeOfType<byte[]>().Which.Should().Equal(Encoding.UTF8.GetBytes(Json));
    }

    [Fact]
    public async Task A_claim_check_reads_the_stream_asynchronously()
    {
        var repo = new InMemoryClaimCheckRepository();
        var exchange = new Exchange(new Message(new AsyncOnlyStream(Json)));

        await new ClaimCheckProcessor(repo, ClaimCheckOperation.Set, "doc").Process(exchange);
        await new ClaimCheckProcessor(repo, ClaimCheckOperation.GetAndRemove, "doc").Process(exchange);

        exchange.In.Body.Should().BeOfType<byte[]>().Which.Should().Equal(Encoding.UTF8.GetBytes(Json));
    }

    [Fact]
    public async Task A_validator_that_does_not_read_the_body_leaves_the_stream()
    {
        var stream = new AsyncOnlyStream(Json);
        var exchange = new Exchange(new Message(stream));
        exchange.In.Headers["kind"] = "order";

        await new ValidateProcessor(new PredicateValidator(e => e.In.GetHeader<string>("kind") == "order", "kind")).Process(exchange);

        exchange.In.Body.Should().BeSameAs(stream);
    }
}
