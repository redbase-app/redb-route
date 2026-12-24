using redb.Route.Llm.Engine.Storage;
using redb.Route.Tests.Llm.TestHelpers;

namespace redb.Route.Tests.Llm;

/// <summary>
/// <c>conversation=property</c> on the scheduled agent (<c>From("llm://...?schedule=...")</c>) keys the run by the id of the
/// agent's route: the tick's run is persisted under it, though the engine runs before the exchange enters the route.
/// </summary>
public sealed class LlmConsumerConversationTests
{
    [Fact]
    public async Task A_scheduled_agent_with_conversation_property_persists_its_run_under_the_route_id()
    {
        var fake = new FakeProvider().EnqueueText("tick!", tokensIn: 1, tokensOut: 1);
        var store = new InMemoryConversationStore();
        await using var host = LiveLlmHost.Build(conversation: store);
        host.AddFactory("fake", new LlmConnectionFactory
        {
            Name = "fake",
            Provider = "fake",
            ModelId = fake.ModelId,
            PrebuiltProvider = fake
        });

        await host.StartAsync(r => r.From("llm://fake?schedule=200ms&initialBodyRef=go&conversation=property")
            .RouteId("agent")
            .To("mock:ticks"));

        var sink = host.Mock("mock:ticks");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (sink.ReceivedCount == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        sink.ReceivedCount.Should().BeGreaterThan(0, "a tick reaches the route");

        (await store.LoadTreeAsync("agent")).Should().NotBeEmpty("the tick's run is persisted under the route id");
    }
}
