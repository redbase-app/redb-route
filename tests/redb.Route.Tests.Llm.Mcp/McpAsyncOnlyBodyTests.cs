using redb.Route.Tests.Shared;

namespace redb.Route.Tests.Llm.Mcp;

/// <summary>Tool call arguments from a body stream that allows only asynchronous reads (Kestrel's request body).</summary>
public sealed class McpAsyncOnlyBodyTests
{
    [Fact]
    public async Task An_async_only_stream_is_the_arguments()
    {
        var exchange = new Exchange(new Message(new AsyncOnlyStream("""{"city":"Zürich"}""")));

        var arguments = await McpProducer.ParseArgumentsAsync(exchange, CancellationToken.None);

        arguments!["city"]!.GetValue<string>().Should().Be("Zürich");
        exchange.In.Body.Should().BeOfType<byte[]>();
    }
}
