using System.Xml.Linq;
using AwesomeAssertions;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.Xml;

namespace redb.Route.Tests.Xml;

/// <summary>
/// The pool attributes of Camel's XML DSL: <c>executorService</c> on <c>&lt;wireTap&gt;</c>, <c>parallelProcessing</c>
/// and <c>executorService</c> on <c>&lt;onCompletion&gt;</c>, in the loaded route and in the generated C#.
/// </summary>
public class PoolAttributesXmlTests : IAsyncLifetime
{
    private readonly RouteContext _context = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private const string Routes = """
        <routes xmlns="urn:redb:route:1.0">
          <route id="pool-xml">
            <from uri="direct://pool-xml"/>
            <onCompletion parallelProcessing="true"><removeHeader name="a"/></onCompletion>
            <onCompletion executorService="audit"><removeHeader name="b"/></onCompletion>
            <wireTap uri="direct://pool-xml-sink" executorService="audit"/>
            <wireTap uri="direct://pool-xml-sink"/>
          </route>
          <route id="pool-xml-sink">
            <from uri="direct://pool-xml-sink"/>
            <removeBody/>
          </route>
        </routes>
        """;

    [Fact]
    public async Task TheAttributes_LoadAndBuild_WithTheNamedProfileRegistered()
    {
        _context.AddThreadPoolProfile("audit", new ThreadPoolProfile { MaxConcurrency = 4 });
        _context.AddXmlRoutesFromContent(Routes, "<inline>");

        var act = () => _context.Start();

        await act.Should().NotThrowAsync();
        _context.Routes.Select(r => r.RouteId).Should().Contain("pool-xml");
    }

    [Theory]
    [InlineData("""<wireTap uri="direct://x" executorService="no-such-pool"/>""")]
    [InlineData("""<onCompletion executorService="no-such-pool"><removeBody/></onCompletion>""")]
    public async Task AnUnknownProfile_FailsTheRouteBuild_NamingIt(string step)
    {
        _context.AddXmlRoutesFromContent($"""
            <routes xmlns="urn:redb:route:1.0">
              <route id="pool-xml-unknown"><from uri="direct://pool-xml-unknown"/>{step}<removeBody/></route>
              <route id="pool-xml-x"><from uri="direct://x"/><removeBody/></route>
            </routes>
            """, "<inline>");

        var act = () => _context.Start();

        await act.Should().ThrowAsync<Exception>().Where(e => Mentions(e, "no-such-pool"));
    }

    [Fact]
    public void TheGeneratedCode_CarriesTheAttributes()
    {
        var code = XmlCodeGenerator.Generate(XDocument.Parse(Routes), "Pools", "Tests.Generated", sourceName: "<inline>");

        code.Should().Contain("WireTap(\"direct://pool-xml-sink\", executorService: \"audit\")");
        code.Should().Contain("ParallelProcessing()");
        code.Should().Contain("ExecutorService(\"audit\")");
    }

    private static bool Mentions(Exception? e, string text)
    {
        for (; e is not null; e = e.InnerException)
            if (e.Message.Contains(text, StringComparison.Ordinal))
                return true;
        return false;
    }
}
