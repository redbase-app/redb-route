using redb.Route.Abstractions;
using redb.Route.Amqp;
using redb.Route.Core;

namespace redb.Route.Tests.Amqp;

/// <summary>
/// A list body at the AMQP 1.0 producer: it sends no list, so a list of IMessage is refused with the advice to Split it
/// and a plain list is refused; neither goes out as the type name. Expects ActiveMQ Artemis at localhost:5673.
/// </summary>
[Trait("Category", "Integration")]
public sealed class AmqpListRefusalTests
{
    private const string Connection = "host=localhost&port=5673&user=admin&password=admin";

    private static async Task<AmqpProducer> StartProducer(string address)
    {
        var uri = EndpointUriParser.Parse($"amqp://{address}?{Connection}");
        var producer = (AmqpProducer)((AmqpEndpoint)new AmqpComponent().CreateEndpoint(uri)).CreateProducer();
        await producer.Start();
        return producer;
    }

    [Fact]
    public async Task A_list_of_messages_is_refused_with_the_advice_to_split_it()
    {
        var producer = await StartProducer($"list.{Guid.NewGuid():N}");
        try
        {
            var act = () => producer.Process(new Exchange(new Message(new List<IMessage> { new Message("a") })));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Split the list*");
        }
        finally
        {
            await producer.Stop();
        }
    }

    [Fact]
    public async Task A_plain_list_is_refused()
    {
        var producer = await StartProducer($"list.{Guid.NewGuid():N}");
        try
        {
            var act = () => producer.Process(new Exchange(new Message(new List<int> { 1 })));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*List*IMessage*");
        }
        finally
        {
            await producer.Stop();
        }
    }
}
