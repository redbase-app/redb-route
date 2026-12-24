using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Expressions;
using redb.Route.File;

namespace redb.Route.Tests.File;

/// <summary>
/// A consumer that streams its body (an HTTP request, an S3 object, an SFTP file read with <c>streamBody</c>) hands the
/// route a stream that cannot seek. An XSD check, XPath or JsonPath read it to its end and left the body as that spent
/// stream, so the file the route wrote next was empty. Such a step reads the stream once and leaves the bytes it read
/// as the body; the source stream is closed.
/// </summary>
public sealed class StreamBodyReadBeforeWriteTests : IDisposable
{
    private const string Xsd =
        """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="order">
            <xs:complexType><xs:sequence>
              <xs:element name="name" type="xs:string"/>
            </xs:sequence></xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string Xml = "<order><name>Café</name></order>";
    private const string Json = """{"order":{"name":"Café"}}""";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "redb-stream-body-" + Guid.NewGuid().ToString("N")[..12]);

    public StreamBodyReadBeforeWriteTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Out => "file:///" + _root.Replace("\\", "/").TrimStart('/') + "?fileName=out.txt";

    private async Task<string> RouteAndRead(Func<IRouteDefinition, IRouteDefinition> step, ForwardOnlyStream body)
    {
        await using var ctx = new RouteContext();
        ctx.AddComponent(new FileComponent());
        ctx.AddRoutes(r => step(r.From("direct://in")).To(Out));
        await ctx.Start();

        using (var template = new ProducerTemplate(ctx))
        {
            template.Start();
            var exchange = Exchange.Create(new Message(body), null);
            await template.SendAsync("direct://in", exchange);
            exchange.Exception.Should().BeNull();
        }

        var written = await System.IO.File.ReadAllTextAsync(Path.Combine(_root, "out.txt"), Encoding.UTF8);
        written.Should().Be(body.Text, "the file holds the document the step read");
        body.Disposed.Should().BeTrue("the step read the source stream to its end and closed it");
        return written;
    }

    [Fact]
    public async Task An_XSD_check_then_a_file_write_keeps_the_document()
    {
        var written = await RouteAndRead(r => r.ValidateXsd(Xsd), new ForwardOnlyStream(Xml));

        written.Should().Be(Xml);
    }

    [Fact]
    public async Task An_XPath_header_then_a_file_write_keeps_the_document()
    {
        var written = await RouteAndRead(r => r.SetHeader("name", new XPathExpression("/order/name/text()")), new ForwardOnlyStream(Xml));

        written.Should().Be(Xml);
    }

    [Fact]
    public async Task A_JsonPath_header_then_a_file_write_keeps_the_document()
    {
        var written = await RouteAndRead(r => r.SetHeader("name", new JsonPathExpression("$.order.name")), new ForwardOnlyStream(Json));

        written.Should().Be(Json);
    }

    [Fact]
    public async Task A_jpath_template_then_a_file_write_keeps_the_document()
    {
        var written = await RouteAndRead(r => r.SetHeader("name", new StringExpression("${jpath($.order.name)}")), new ForwardOnlyStream(Json));

        written.Should().Be(Json);
    }

    [Fact]
    public async Task Two_reads_of_one_stream_see_the_same_document()
    {
        await using var ctx = new RouteContext();
        ctx.AddRoutes(r => r.From("direct://twice")
            .SetHeader("first", new XPathExpression("/order/name/text()"))
            .SetHeader("second", new XPathExpression("/order/name/text()")));
        await ctx.Start();
        using var template = new ProducerTemplate(ctx);
        template.Start();

        var exchange = Exchange.Create(new Message(new ForwardOnlyStream(Xml)), null);
        await template.SendAsync("direct://twice", exchange);

        exchange.Exception.Should().BeNull();
        exchange.In.GetHeader<string>("first").Should().Be("Café");
        exchange.In.GetHeader<string>("second").Should().Be("Café");
        exchange.In.Body.Should().BeOfType<byte[]>().Which.Should().Equal(Encoding.UTF8.GetBytes(Xml));
    }

    /// <summary>A stream that reads forward only, as a network body does, and tells whether it was closed.</summary>
    private sealed class ForwardOnlyStream(string text) : Stream
    {
        private readonly MemoryStream _inner = new(Encoding.UTF8.GetBytes(text));

        public string Text => text;

        public bool Disposed { get; private set; }

        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
