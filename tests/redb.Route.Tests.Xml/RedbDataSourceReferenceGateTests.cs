using AwesomeAssertions;
using redb.Route.Sql;
using redb.Route.Xml;
using redb.Route.Xml.Packaging;

namespace redb.Route.Tests.Xml;

/// <summary>
/// <c>dataSource=redb</c> and <c>dataSource=redb:&lt;name&gt;</c> name the <c>sql:</c> data source redb.Route.Core registers at
/// start, so the package gate does not report them as references no <c>&lt;bean&gt;</c> declares. Any other undeclared data
/// source is still the usual warning.
/// </summary>
public sealed class RedbDataSourceReferenceGateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "redb-xml-redbds-" + Guid.NewGuid().ToString("N"));

    public RedbDataSourceReferenceGateTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly IReadOnlyList<CatalogComponent> Catalog = ComponentCatalog.Build([new SqlComponent()]);

    private IEnumerable<string> Undeclared(string step)
    {
        var dir = RouteProjectScaffold.Create(_root, "Rds" + Guid.NewGuid().ToString("N")[..6]);
        File.WriteAllText(Path.Combine(dir, "routes", "main.route.xml"), $"""
            <routes xmlns="urn:redb:route:1.0">
              <route id="send">
                <from uri="direct://in"/>
                {step}
              </route>
            </routes>
            """);
        return RoutePackage.Check(dir, "p", "1.0.0", catalog: Catalog).Warnings
            .Select(w => w.Message)
            .Where(m => m.Contains("is not declared by any <bean>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""<to uri="sql:INSERT INTO t (a) VALUES (:#a)?dataSource=redb"/>""")]
    [InlineData("""<to uri="sql:INSERT INTO t (a) VALUES (:#a)?dataSource=#redb"/>""")]
    [InlineData("""<to uri="sql:INSERT INTO t (a) VALUES (:#a)?dataSource=redb:orders"/>""")]
    [InlineData("""<to uri="sql:INSERT INTO t (a) VALUES (:#a)?dataSource=#redb:orders"/>""")]
    public void TheRedbDataSource_IsNotAnUndeclaredReference(string step)
    {
        Undeclared(step).Should().BeEmpty();
    }

    [Fact]
    public void AnotherUndeclaredDataSource_IsStillReported()
    {
        Undeclared("""<to uri="sql:INSERT INTO t (a) VALUES (:#a)?dataSource=main"/>""")
            .Should().ContainSingle().Which.Should().StartWith("'#main' is not declared");
    }
}
