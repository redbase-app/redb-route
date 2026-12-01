using System.Text;
using RabbitMQ.Client;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.RabbitMQ;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// A list body at the RabbitMQ producer: each element of a list of IMessage is its own message with its own body,
/// headers and routing; a plain list and a list at a request-reply producer are refused; a failure in the middle stops
/// the list and the messages sent stay. Queues are durable (RabbitMQ 4.3 refuses transient non-exclusive ones).
/// </summary>
[Trait("Category", "Integration")]
public sealed class RabbitMQListSendTests
{
    private const string Connection = "host=localhost&port=5672&username=admin&password=admin";

    private static async Task<IConnection> ConnectAsync()
        => await new ConnectionFactory { HostName = "localhost", Port = 5672, UserName = "admin", Password = "admin" }.CreateConnectionAsync();

    private static async Task<RabbitMQProducer> StartProducer(string queue, string options = "")
    {
        var uri = EndpointUriParser.Parse($"rabbitmq://{queue}?{Connection}&declare=true{options}");
        var producer = (RabbitMQProducer)((RabbitMQEndpoint)new RabbitMQComponent().CreateEndpoint(uri)).CreateProducer();
        await producer.Start();
        return producer;
    }

    private static async Task<List<(string Body, IReadOnlyBasicProperties Properties)>> TakeAll(IChannel channel, string queue, int expected)
    {
        var got = new List<(string, IReadOnlyBasicProperties)>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (got.Count < expected && DateTime.UtcNow < deadline)
        {
            var item = await channel.BasicGetAsync(queue, autoAck: true);
            if (item is null) { await Task.Delay(100); continue; }
            got.Add((Encoding.UTF8.GetString(item.Body.Span), item.BasicProperties));
        }
        return got;
    }

    private static string? Header(IReadOnlyBasicProperties properties, string name)
        => properties.Headers is not null && properties.Headers.TryGetValue(name, out var value)
            ? value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : value?.ToString()
            : null;

    [Fact]
    public async Task Each_message_of_a_list_is_its_own_message_with_its_own_body_and_headers()
    {
        var queue = $"list-{Guid.NewGuid():N}";
        var producer = await StartProducer(queue);
        var a = new Message("a"); a.Headers["X-Record"] = "rec-a";
        var b = new Message("b"); b.Headers["X-Record"] = "rec-b";
        var parent = new Exchange(new Message(new List<IMessage> { a, b }));
        parent.In.Headers["X-Parent"] = "must-not-travel";

        await producer.Process(parent);
        await producer.Stop();

        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        var got = await TakeAll(channel, queue, 2);
        await channel.QueueDeleteAsync(queue);

        got.Select(g => g.Body).Should().Equal("a", "b");
        got.Select(g => Header(g.Properties, "X-Record")).Should().Equal("rec-a", "rec-b");
        got.Should().AllSatisfy(g => Header(g.Properties, "X-Parent").Should().BeNull());
    }

    [Fact]
    public async Task A_plain_list_is_refused()
    {
        var queue = $"list-plain-{Guid.NewGuid():N}";
        var producer = await StartProducer(queue);
        try
        {
            var act = () => producer.Process(new Exchange(new Message(new List<int> { 1, 2 })));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*List*IMessage*");
        }
        finally
        {
            await producer.Stop();
            await using var connection = await ConnectAsync();
            await using var channel = await connection.CreateChannelAsync();
            (await channel.MessageCountAsync(queue)).Should().Be(0, "nothing, not even the type name, was sent");
            await channel.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task A_list_at_a_request_reply_producer_is_refused()
    {
        var queue = $"list-rpc-{Guid.NewGuid():N}";
        var producer = await StartProducer(queue, "&replyTo=true&timeout=5");
        try
        {
            var act = () => producer.Process(new Exchange(new Message(new List<IMessage> { new Message("a"), new Message("b") })));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Split the list for request-reply*");
        }
        finally
        {
            await producer.Stop();
            await using var connection = await ConnectAsync();
            await using var channel = await connection.CreateChannelAsync();
            await channel.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task A_failure_in_the_middle_stops_the_list_and_the_messages_sent_stay()
    {
        // The routing key comes from each element's header; the second one routes nowhere, and mandatory turns that
        // into a failure of its send.
        var queue = $"list-mid-{Guid.NewGuid():N}";
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
        var uri = EndpointUriParser.Parse(
            $"rabbitmq://?{Connection}&exchange=amq.direct&routingKey=${{header.rk}}&mandatory=true");
        var producer = (RabbitMQProducer)((RabbitMQEndpoint)new RabbitMQComponent().CreateEndpoint(uri)).CreateProducer();
        await producer.Start();
        await channel.QueueBindAsync(queue, "amq.direct", queue);

        var first = new Message("first"); first.Headers["rk"] = queue;
        var lost = new Message("nowhere"); lost.Headers["rk"] = $"no-queue-{Guid.NewGuid():N}";
        var third = new Message("third"); third.Headers["rk"] = queue;
        var act = () => producer.Process(new Exchange(new Message(new List<IMessage> { first, lost, third })));

        await act.Should().ThrowAsync<RabbitMQUnroutableException>();
        await producer.Stop();
        (await TakeAll(channel, queue, 1)).Select(g => g.Body).Should().Equal("first");
        (await channel.MessageCountAsync(queue)).Should().Be(0, "the list stopped at the failure");
        await channel.QueueDeleteAsync(queue);
    }
}
