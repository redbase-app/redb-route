using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Expressions;
using redb.Route.Validation;

namespace redb.Route.Tests.Validation;

/// <summary>
/// The JSON Schema check serialized a byte array as an object (a base64 string no schema of an object accepts) and a
/// stream as its properties, so the JSON a file or HTTP consumer hands over failed it. JSON is read as UTF-8, a UTF-8
/// byte order mark is dropped, and UTF-16 and UTF-32 are recognised by their byte order mark; JsonPath reads the same
/// way. A stream that cannot seek is read once and its bytes become the body.
/// </summary>
public sealed class JsonBodyBytesTests
{
    private const string Schema =
        """
        {
          "type": "object",
          "required": ["name", "total"],
          "properties": { "name": { "type": "string" }, "total": { "type": "number" } }
        }
        """;

    private static string Order(string total = "12.5") => $$"""{"name":"Café","total":{{total}}}""";

    private static byte[] With(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    public static TheoryData<string, byte[]> Encodings() => new()
    {
        { "UTF-8, no mark", Encoding.UTF8.GetBytes(Order()) },
        { "UTF-8 with a byte order mark", With(new UTF8Encoding(true), Order()) },
        { "UTF-16 LE with a byte order mark", With(new UnicodeEncoding(false, true), Order()) },
        { "UTF-16 BE with a byte order mark", With(new UnicodeEncoding(true, true), Order()) },
        { "UTF-32 LE with a byte order mark", With(new UTF32Encoding(false, true), Order()) },
        { "UTF-32 BE with a byte order mark", With(new UTF32Encoding(true, true), Order()) },
    };

    private static IExchange Exchange(object body) => new Exchange(new Message(body));

    [Theory]
    [MemberData(nameof(Encodings))]
    public void The_schema_check_reads_bytes_as_JSON(string encoding, byte[] body)
    {
        var result = new JsonSchemaValidator(Schema).Validate(Exchange(body));

        result.IsValid.Should().BeTrue($"{encoding}: {string.Join("; ", result.Errors)}");
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void The_schema_check_reads_a_seekable_stream_and_leaves_it_where_it_was(string encoding, byte[] body)
    {
        var stream = new MemoryStream(body);
        var exchange = Exchange(stream);

        var result = new JsonSchemaValidator(Schema).Validate(exchange);

        result.IsValid.Should().BeTrue($"{encoding}: {string.Join("; ", result.Errors)}");
        stream.Position.Should().Be(0);
        exchange.In.Body.Should().BeSameAs(stream);
    }

    [Fact]
    public void The_schema_check_of_bytes_still_refuses_an_invalid_value()
    {
        var result = new JsonSchemaValidator(Schema).Validate(Exchange(Encoding.UTF8.GetBytes(Order(total: "\"abc\""))));

        result.IsValid.Should().BeFalse();
        string.Join("; ", result.Errors).Should().Contain("total");
    }

    [Fact]
    public void The_schema_check_keeps_a_forward_only_stream_as_its_bytes()
    {
        var bytes = Encoding.UTF8.GetBytes(Order());
        var exchange = Exchange(new ForwardOnly(bytes));

        var result = new JsonSchemaValidator(Schema).Validate(exchange);

        result.IsValid.Should().BeTrue(string.Join("; ", result.Errors));
        exchange.In.Body.Should().BeOfType<byte[]>().Which.Should().Equal(bytes);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void JsonPath_reads_bytes_in_the_same_encodings(string encoding, byte[] body)
    {
        new JsonPathExpression("$.name").Evaluate<string>(Exchange(body)).Should().Be("Café", encoding);
        new JsonPathExpression("$.name").Evaluate<string>(Exchange(new MemoryStream(body))).Should().Be("Café", encoding);
    }

    private sealed class ForwardOnly(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
    }
}
