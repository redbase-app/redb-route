using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Kafka;
using redb.Route.Processors;
using redb.Route.Transactions;
using RouteMessage = redb.Route.Core.Message;

namespace redb.Route.Tests.Kafka;

/// <summary>
/// <see cref="KafkaHeaders.OverrideTopic"/> and <see cref="KafkaHeaders.OverrideTimestamp"/> against the three-broker
/// stand: a record lands in the overriding topic with the overriding timestamp, at once, deferred to a
/// <c>.Transacted()</c> block and inside a Kafka transaction; a list follows camel-kafka's <c>createRecordIterable</c>
/// (the exchange's topic once for every element, an element's own override first); a bad value sends nothing.
/// </summary>
[Trait("Category", "Integration")]
public sealed class KafkaOverrideHeadersIntegrationTests : IAsyncLifetime
{
    private const string BootstrapServers = "localhost:29092,localhost:29094,localhost:29096";
    // A recent stamp: a record older than the topic's retention.ms (7 days by default) is deleted by the broker's next
    // retention check, before the test reads it.
    private static readonly long Stamp = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeMilliseconds();

    public Task InitializeAsync() => KafkaReadiness.GroupCoordinatorAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<string> CreateTopic(string name)
    {
        var topic = $"override-{name}-{Guid.NewGuid():N}";
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);
        return topic;
    }

    private static async Task<KafkaProducer> StartProducer(string topic, string? query = null)
    {
        var uri = EndpointUriParser.Parse($"kafka://{topic}?brokers={BootstrapServers}{(query is null ? "" : "&" + query)}");
        var producer = (KafkaProducer)((KafkaEndpoint)new KafkaComponent().CreateEndpoint(uri)).CreateProducer();
        await producer.Start();
        return producer;
    }

    /// <summary>Reads <paramref name="topic"/> from the start until <paramref name="expected"/> records or the wait ends.</summary>
    private static List<ConsumeResult<string, byte[]>> Read(string topic, int expected, int seconds = 60)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = BootstrapServers, GroupId = $"verify-{Guid.NewGuid():N}", AutoOffsetReset = AutoOffsetReset.Earliest,
            IsolationLevel = IsolationLevel.ReadCommitted,
        };
        using var consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        consumer.Subscribe(topic);
        var records = new List<ConsumeResult<string, byte[]>>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (DateTime.UtcNow < deadline && records.Count < expected)
        {
            try
            {
                var result = consumer.Consume(TimeSpan.FromMilliseconds(250));
                if (result?.Message is not null) records.Add(result);
            }
            catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
            {
                // A topic just created, and not written to, may not be known yet to the broker the consumer asks.
            }
        }
        consumer.Close();
        return records;
    }

    /// <summary>Reads for a few seconds and expects nothing: the topic stayed empty.</summary>
    private static List<ConsumeResult<string, byte[]>> ReadNothing(string topic) => Read(topic, expected: 1, seconds: 8);

    private static string Body(ConsumeResult<string, byte[]> record) => Encoding.UTF8.GetString(record.Message.Value);

    private static Exchange Overridden(string body, string topic, object? timestamp = null)
    {
        var exchange = new Exchange(new RouteMessage(body));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = topic;
        if (timestamp is not null) exchange.In.Headers[KafkaHeaders.OverrideTimestamp] = timestamp;
        return exchange;
    }

    private static void ShouldBeTheOverride(ConsumeResult<string, byte[]> record, string body)
    {
        Body(record).Should().Be(body);
        record.Message.Timestamp.UnixTimestampMs.Should().Be(Stamp);
        record.Message.Timestamp.Type.Should().Be(TimestampType.CreateTime);
        record.Message.Headers.Should().NotContain(h => h.Key.StartsWith("CamelKafkaOverride"), "the headers never go on the wire");
    }

    [Fact]
    public async Task A_record_lands_in_the_overriding_topic_with_the_overriding_timestamp()
    {
        var configured = await CreateTopic("configured");
        var other = await CreateTopic("other");
        var producer = await StartProducer(configured);
        var exchange = Overridden("moved", other, Stamp);
        try
        {
            await producer.Process(exchange);
        }
        finally
        {
            await producer.Stop();
        }

        ShouldBeTheOverride(Read(other, 1).Single(), "moved");
        ReadNothing(configured).Should().BeEmpty();
        exchange.In.Headers.Should().NotContainKey(KafkaHeaders.OverrideTopic).And.NotContainKey(KafkaHeaders.OverrideTimestamp);
    }

    [Fact]
    public async Task A_send_deferred_to_a_transacted_block_keeps_the_overrides()
    {
        var configured = await CreateTopic("configured");
        var other = await CreateTopic("other");
        var producer = await StartProducer(configured, "transacted=true");
        try
        {
            await new TransactedProcessor(new DelegateProcessor((ex, ct) => producer.Process(ex, ct)), new TransactionPolicy())
                .Process(Overridden("deferred", other, Stamp));
        }
        finally
        {
            await producer.Stop();
        }

        ShouldBeTheOverride(Read(other, 1).Single(), "deferred");
        ReadNothing(configured).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Kafka_transaction_sends_to_the_overriding_topic_with_the_overriding_timestamp()
    {
        var configured = await CreateTopic("configured");
        var other = await CreateTopic("other");
        var producer = await StartProducer(configured, "transactionalIdPrefix=override-topic");
        try
        {
            await producer.Process(Overridden("in-tx", other, Stamp));
            await producer.Process(new Exchange(new RouteMessage("stays")));
        }
        finally
        {
            await producer.Stop();
        }

        ShouldBeTheOverride(Read(other, 1).Single(), "in-tx");
        Body(Read(configured, 1).Single()).Should().Be("stays", "the override is per message; the producer's topic is unchanged");
    }

    [Fact]
    public async Task A_list_of_IMessage_takes_each_element_s_override_and_the_exchange_s_topic_for_the_rest()
    {
        var configured = await CreateTopic("configured");
        var listTopic = await CreateTopic("list");
        var own = await CreateTopic("own");
        var producer = await StartProducer(configured);
        var first = new RouteMessage("own") { Headers = { [KafkaHeaders.OverrideTopic] = own, [KafkaHeaders.OverrideTimestamp] = Stamp } };
        var elements = new List<IMessage> { first, new RouteMessage("list") };
        var parent = new Exchange(new RouteMessage(elements));
        parent.In.Headers[KafkaHeaders.OverrideTopic] = listTopic;
        parent.In.Headers[KafkaHeaders.OverrideTimestamp] = Stamp + 1; // camel-kafka does not read it for a list
        try
        {
            await producer.Process(parent);
        }
        finally
        {
            await producer.Stop();
        }

        ShouldBeTheOverride(Read(own, 1).Single(), "own");
        var fallback = Read(listTopic, 1).Single();
        Body(fallback).Should().Be("list");
        fallback.Message.Timestamp.UnixTimestampMs.Should().NotBe(Stamp + 1);
        ReadNothing(configured).Should().BeEmpty();
        first.Headers.Should().NotContainKey(KafkaHeaders.OverrideTopic, "Camel removes it from the element");
        parent.In.Headers.Should().NotContainKey(KafkaHeaders.OverrideTopic);
    }

    [Fact]
    public async Task A_plain_list_sends_every_element_to_the_exchange_s_overriding_topic()
    {
        var configured = await CreateTopic("configured");
        var other = await CreateTopic("other");
        var producer = await StartProducer(configured);
        var exchange = new Exchange(new RouteMessage(new List<string> { "a", "b", "c" }));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = other;
        try
        {
            await producer.Process(exchange);
        }
        finally
        {
            await producer.Stop();
        }

        Read(other, 3).Select(Body).Should().Equal("a", "b", "c");
        ReadNothing(configured).Should().BeEmpty();
    }

    [Fact]
    public async Task A_bad_override_sends_nothing()
    {
        var configured = await CreateTopic("configured");
        var producer = await StartProducer(configured);
        try
        {
            var badTopic = () => producer.Process(Overridden("bad-topic", ""));
            var badStamp = () => producer.Process(Overridden("bad-stamp", configured, "yesterday"));

            await badTopic.Should().ThrowAsync<ArgumentException>().WithMessage($"The {KafkaHeaders.OverrideTopic} header*");
            await badStamp.Should().ThrowAsync<ArgumentException>().WithMessage($"The {KafkaHeaders.OverrideTimestamp} header*");
        }
        finally
        {
            await producer.Stop();
        }

        ReadNothing(configured).Should().BeEmpty();
    }
}
