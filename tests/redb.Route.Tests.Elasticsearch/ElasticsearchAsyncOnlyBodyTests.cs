using redb.Route.Core;
using redb.Route.Elasticsearch;
using redb.Route.Tests.Shared;

namespace redb.Route.Tests.Elasticsearch;

/// <summary>An index or update body stream that allows only asynchronous reads (Kestrel's request body) is read asynchronously.</summary>
public sealed class ElasticsearchAsyncOnlyBodyTests
{
    [Fact]
    public async Task An_async_only_stream_is_the_document()
    {
        var exchange = new Exchange(new Message(new AsyncOnlyStream("""{"name":"Café"}""")));

        var document = await ElasticsearchProducer.ReadBodyAsJsonObjectAsync(exchange, CancellationToken.None);

        document["name"]!.GetValue<string>().Should().Be("Café");
        exchange.In.Body.Should().BeOfType<byte[]>();
    }
}
