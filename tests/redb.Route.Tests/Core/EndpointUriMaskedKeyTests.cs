using System.Text.RegularExpressions;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Components;

namespace redb.Route.Tests.Core;

/// <summary>
/// <see cref="EndpointUri.MaskedKey"/>: the form of <c>Sanitize(NormalizedKey)</c>, masked one parsed parameter at a
/// time, so a secret holding '&amp;' or '=' is masked whole. <see cref="EndpointUri.NormalizedKey"/> and the route id
/// built from it stay as they were.
/// </summary>
public class EndpointUriMaskedKeyTests
{
    [Theory]
    [InlineData("x://q?group=g&password=a%26b", "x://q?group=g&password=****")]
    [InlineData("x://q?password=a%3Db", "x://q?password=****")]
    [InlineData("x://q?token=a%26b%3Dc&b=1", "x://q?b=1&token=****")]
    [InlineData("amqp://user:pw@host/q?x=1", "amqp://user:****@host/q?x=1")]
    [InlineData("es://idx?nodes=http://u:pw@es:9200", "es://idx?nodes=http://u:****@es:9200")]
    public void Secrets_are_masked_whole(string raw, string expected)
    {
        var uri = EndpointUriParser.Parse(raw);

        uri.MaskedKey.Should().Be(expected);
        uri.MaskedKey.Should().NotContain("pw").And.NotContain("a&b").And.NotContain("b=c");
    }

    [Theory]
    [InlineData("kafka://orders?brokers=localhost:9092&groupId=billing")]
    [InlineData("sql:SELECT * FROM t WHERE a = :#a?dataSource=main")]
    [InlineData("x://q?filter=a=b&z=1")]
    [InlineData("seda:orders")]
    [InlineData("http://edi:s3cr3t@partner.example/as2?password=p")]
    public void Without_a_secret_holding_an_ampersand_the_form_is_that_of_Sanitize_NormalizedKey(string raw)
    {
        var uri = EndpointUriParser.Parse(raw);

        uri.MaskedKey.Should().Be(EndpointUri.Sanitize(uri.NormalizedKey));
        EndpointUri.Sanitize(uri.MaskedKey).Should().Be(uri.MaskedKey, "the telemetry helpers sanitize it again");
    }

    [Fact]
    public void Sanitize_of_MaskedKey_keeps_it_for_a_secret_holding_an_ampersand()
    {
        var uri = EndpointUriParser.Parse("x://q?token=a%26b%3Dc&b=1");

        EndpointUri.Sanitize(uri.MaskedKey).Should().Be(uri.MaskedKey);
    }

    [Fact]
    public void NormalizedKey_and_the_route_id_are_unchanged()
    {
        var uri = EndpointUriParser.Parse("x://q?group=g&password=a%26b");

        uri.NormalizedKey.Should().Be("x://q?group=g&password=a&b");
        RouteIdFactory.ForEndpoint(uri).Should().Be(RouteIdFactory.ForEndpoint(EndpointUriParser.Parse("x://q?password=a%26b&group=g")));
        RouteIdFactory.ForEndpoint(uri).Should().Be(PinnedRouteId, "the id is computed from NormalizedKey as before");
    }

    // RouteIdFactory.ForEndpoint of x://q?group=g&password=a%26b before MaskedKey existed.
    private const string PinnedRouteId = "x-q-852d58ba-8c60-5e2d-b2cd-0faf776a3ff0";

    [Fact]
    public void The_masked_key_is_built_once_per_uri()
    {
        var uri = EndpointUriParser.Parse("x://q?password=a%26b");

        ReferenceEquals(uri.MaskedKey, uri.MaskedKey).Should().BeTrue();
        (uri with { }).MaskedKey.Should().Be(uri.MaskedKey);
    }

    [Fact]
    public void No_source_masks_the_joined_NormalizedKey()
    {
        var joined = new Regex(@"Sanitize\([^()]*NormalizedKey\)");
        var hits = SourceLines()
            .Where(x => !x.File.EndsWith("EndpointUri.cs", StringComparison.Ordinal) && joined.IsMatch(x.Line))
            .Select(x => x.Where)
            .ToList();

        hits.Should().BeEmpty("Sanitize of the joined NormalizedKey shows the tail of a secret holding '&': use MaskedKey");
    }

    [Fact]
    public void No_connector_hands_the_raw_NormalizedKey_to_a_span_or_a_text()
    {
        // A connector names its endpoint in span tags and texts; only the Quartz job identity keeps the raw key.
        var core = "redb.Route" + Path.DirectorySeparatorChar;
        var hits = SourceLines()
            .Where(x => !x.Where.StartsWith(core, StringComparison.Ordinal)
                        && x.Line.Contains("Uri.NormalizedKey", StringComparison.Ordinal)
                        && !x.Line.Contains("EndpointUriKey => _endpoint.Uri.NormalizedKey", StringComparison.Ordinal))
            .Select(x => x.Where)
            .ToList();

        hits.Should().BeEmpty("a span tag or a text built from NormalizedKey shows the tail of a secret holding '&': use MaskedKey");
    }

    private static IEnumerable<(string File, string Line, string Where)> SourceLines()
    {
        var src = FindRouteSrc();
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: line, Where: $"{Path.GetRelativePath(src, f)}:{i + 1}")))
            .Where(x => !x.Line.TrimStart().StartsWith("///", StringComparison.Ordinal));
    }

    private static string FindRouteSrc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "redb.Route", "src");
            if (Directory.Exists(candidate)) return candidate;
            candidate = Path.Combine(dir.FullName, "src", "redb.Route");
            if (Directory.Exists(candidate) && dir.Name == "redb.Route") return Path.Combine(dir.FullName, "src");
        }
        throw new DirectoryNotFoundException("redb.Route/src was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void A_masked_key_read_before_the_options_are_bound_is_masked_after_the_bind()
    {
        // The [Sensitive] harvest runs at the first bind of the options type; a neutral name is masked only by it.
        var uri = EndpointUriParser.Parse("x://q?maskedKeyProbeWord=open-sesame&b=1");
        uri.MaskedKey.Should().Be("x://q?b=1&maskedKeyProbeWord=open-sesame");

        new LateSensitiveOptions().BindFromUri(uri.RawParameters);

        uri.MaskedKey.Should().Be("x://q?b=1&maskedKeyProbeWord=****");
    }

    [Fact]
    public void An_endpoint_shown_as_text_masks_a_sensitive_option()
    {
        var uri = EndpointUriParser.Parse("x://q?endpointTextProbeWord=open-sesame&b=1");
        var options = new EndpointTextOptions();
        options.BindFromUri(uri.RawParameters);

        var endpoint = new TextEndpoint(uri, new LogComponent(), options);

        $"{endpoint}".Should().Be("x://q?b=1&endpointTextProbeWord=****");
    }

    private sealed class EndpointTextOptions : EndpointOptions
    {
        [Sensitive]
        public string? EndpointTextProbeWord { get; set; }

        public int B { get; set; }

        public override void Validate() { }
    }

    private sealed class TextEndpoint(EndpointUri uri, IComponent component, EndpointTextOptions options)
        : EndpointBase<EndpointTextOptions>(uri, component, options)
    {
        public override IProducer CreateProducer() => throw new NotSupportedException();

        public override IConsumer CreateConsumer(IProcessor processor) => throw new NotSupportedException();
    }

    private sealed class LateSensitiveOptions : EndpointOptions
    {
        [Sensitive]
        public string? MaskedKeyProbeWord { get; set; }

        public int B { get; set; }

        public override void Validate() { }
    }
}
