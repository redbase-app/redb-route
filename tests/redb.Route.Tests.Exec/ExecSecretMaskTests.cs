using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Exec;

namespace redb.Route.Tests.Exec;

/// <summary>
/// <c>environmentOverrides</c> carries values such as API keys into the spawned process: once the endpoint is bound, the
/// value is masked wherever the URI is rendered (logs, span tags, the dashboard), like any other credential option.
/// </summary>
public sealed class ExecSecretMaskTests
{
    [Fact]
    public async Task The_environment_overrides_are_masked_in_the_rendered_uri()
    {
        const string uri = "exec:/usr/bin/env?environmentOverrides=API_KEY=s3cr3t-value";
        await using var context = new RouteContext();
        context.AddComponent(new ExecComponent());
        context.GetEndpoint(uri); // binds the options, which registers their credential names

        var rendered = EndpointUri.Sanitize(uri);

        rendered.Should().NotContain("s3cr3t-value", "an environment override may hold a secret");
        rendered.Should().Contain("environmentOverrides=****");
    }
}
