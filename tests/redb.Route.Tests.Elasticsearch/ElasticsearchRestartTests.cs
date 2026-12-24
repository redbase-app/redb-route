using redb.Route.Core;
using redb.Route.Elasticsearch;

namespace redb.Route.Tests.Elasticsearch;

/// <summary>
/// An endpoint is cached by the route context and started again after a stop: it builds its client once more instead
/// of failing on a lock the stop had released.
/// </summary>
public sealed class ElasticsearchRestartTests
{
    [Fact]
    public async Task Endpoint_builds_its_client_again_after_a_stop_and_a_start()
    {
        await using var context = new RouteContext();
        context.AddComponent(new ElasticsearchComponent());
        var endpoint = (ElasticsearchEndpoint)context.GetEndpoint("elasticsearch://orders?nodes=http://es.internal:9200");

        var first = await endpoint.GetOrCreateClientAsync();
        await endpoint.Stop();
        await endpoint.Start();

        var second = await endpoint.GetOrCreateClientAsync();

        second.Should().NotBeSameAs(first, "the stop dropped the old client and the start builds a new one");
    }
}
