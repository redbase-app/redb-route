using System.Text;
using System.Xml.Linq;
using redb.Route.Xslt;

namespace redb.Route.Tests.Xslt;

/// <summary>
/// The string an XSLT step returns was written through a <c>StringWriter</c>, so its declaration said
/// <c>encoding="utf-16"</c>. A file, HTTP or broker producer writes the string as UTF-8, and the file then named an
/// encoding it was not in: a reader of those bytes refuses it ("There is no Unicode byte order mark"). The string's
/// declaration now names UTF-8, the encoding producers write text in; the bytes form keeps the stylesheet's own.
/// </summary>
public sealed class XsltOutputDeclarationTests
{
    private const string Input = "<order><name>Café</name></order>";

    private static string Stylesheet(string? encoding) =>
        $"""
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:output method="xml"{(encoding is null ? "" : $" encoding=\"{encoding}\"")}/>
          <xsl:template match="/order"><internal-order name="{"{"}name{"}"}"/></xsl:template>
        </xsl:stylesheet>
        """;

    [Theory]
    [InlineData(null)]
    [InlineData("ISO-8859-1")]
    [InlineData("utf-16")]
    public void The_string_result_declares_the_UTF_8_it_is_written_in(string? stylesheetEncoding)
    {
        var text = (string)XslCompiledTransformEngine.FromContent(Stylesheet(stylesheetEncoding))
            .Transform(Input, XsltOutput.String, null);

        text.Should().StartWith("""<?xml version="1.0" encoding="utf-8"?>""");
        // What a file producer writes by default, read back as a file is read.
        using var written = new MemoryStream(Encoding.UTF8.GetBytes(text));
        XDocument.Load(written).Root!.Attribute("name")!.Value.Should().Be("Café");
    }

    [Fact]
    public void The_bytes_result_keeps_the_encoding_of_the_stylesheet()
    {
        var bytes = (byte[])XslCompiledTransformEngine.FromContent(Stylesheet("ISO-8859-1"))
            .Transform(Input, XsltOutput.Bytes, null);

        Encoding.Latin1.GetString(bytes).Should().StartWith("""<?xml version="1.0" encoding="iso-8859-1"?>""");
        using var written = new MemoryStream(bytes);
        XDocument.Load(written).Root!.Attribute("name")!.Value.Should().Be("Café");
    }
}
