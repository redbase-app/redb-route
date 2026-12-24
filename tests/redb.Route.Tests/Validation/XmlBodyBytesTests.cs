using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Expressions;
using redb.Route.Validation;
using redb.Route.Xslt;

namespace redb.Route.Tests.Validation;

/// <summary>
/// A file, FTP or SFTP consumer hands the route the bytes of the file. The XSD check serialized a byte array as an
/// object (a <c>base64Binary</c> root that no schema declares) and XPath found nothing in it, so a valid file failed
/// both. The steps that read the body as XML take bytes and streams as XML now, in the encoding the document names
/// (its byte order mark or its declaration), not one assumed for all.
/// </summary>
public sealed class XmlBodyBytesTests
{
    private const string Xsd =
        """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="order">
            <xs:complexType><xs:sequence>
              <xs:element name="name" type="xs:string"/>
              <xs:element name="total" type="xs:decimal"/>
            </xs:sequence></xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string Stylesheet =
        """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:output method="text"/>
          <xsl:template match="/order"><xsl:value-of select="name"/></xsl:template>
        </xsl:stylesheet>
        """;

    private static string Order(string total = "12.50", string? declaration = null) =>
        $"{declaration}<order><name>Café</name><total>{total}</total></order>";

    /// <summary>The same document as bytes in the encodings a partner's file comes in.</summary>
    public static TheoryData<string, byte[]> Encodings() => new()
    {
        { "UTF-8, no mark, no declaration", Encoding.UTF8.GetBytes(Order()) },
        { "UTF-8 with a byte order mark", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Order())] },
        {
            "UTF-16 with a byte order mark",
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Order(declaration: "<?xml version=\"1.0\" encoding=\"utf-16\"?>"))]
        },
        {
            "ISO-8859-1 named by the declaration",
            Encoding.Latin1.GetBytes(Order(declaration: "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>"))
        },
    };

    private static IExchange With(object body) => new Exchange(new Message(body));

    [Theory]
    [MemberData(nameof(Encodings))]
    public void The_XSD_check_reads_bytes_as_XML(string encoding, byte[] body)
    {
        var result = new XsdValidator(Xsd).Validate(With(body));

        result.IsValid.Should().BeTrue($"{encoding}: {string.Join("; ", result.Errors)}");
    }

    [Fact]
    public void The_XSD_check_of_bytes_still_refuses_an_invalid_value()
    {
        var result = new XsdValidator(Xsd).Validate(With(Encoding.UTF8.GetBytes(Order(total: "abc"))));

        result.IsValid.Should().BeFalse();
        string.Join("; ", result.Errors).Should().Contain("total");
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void XPath_reads_bytes_as_XML(string encoding, byte[] body)
    {
        var exchange = With(body);

        new XPathExpression("/order/total").Evaluate<decimal>(exchange).Should().Be(12.50m, encoding);
        new XPathExpression("/order/name").Evaluate<string>(exchange).Should().Be("Café", encoding);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void XSLT_reads_bytes_as_XML(string encoding, byte[] body)
    {
        var output = XslCompiledTransformEngine.FromContent(Stylesheet).Transform(body, XsltOutput.String, null);

        output.Should().Be("Café", encoding);
    }

    [Fact]
    public void A_seekable_stream_is_read_as_XML_and_left_where_it_was()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Order()));
        var exchange = With(stream);

        new XsdValidator(Xsd).Validate(exchange).IsValid.Should().BeTrue();
        new XPathExpression("/order/total").Evaluate<decimal>(exchange).Should().Be(12.50m);
        new XPathExpression("/order/name").Evaluate<string>(exchange).Should().Be("Café");
        stream.Position.Should().Be(0);
    }
}
