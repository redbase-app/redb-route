using Confluent.Kafka;
using redb.Route.Core;
using redb.Route.Kafka;
using Message = redb.Route.Core.Message;

namespace redb.Route.Tests.Kafka;

/// <summary>
/// The producer's per-message topic and timestamp, read as camel-kafka's <c>createRecord</c> reads them:
/// <see cref="KafkaHeaders.OverrideTopic"/> wins over the endpoint's topic, <see cref="KafkaHeaders.OverrideTimestamp"/>
/// becomes the record's timestamp in milliseconds since the Unix epoch, both are removed from the message, and a value
/// that is neither is refused before anything is sent.
/// </summary>
public sealed class KafkaOverrideHeadersTests
{
    private static KafkaProducer Producer(string query = "acks=all")
        => (KafkaProducer)new KafkaComponent()
            .CreateEndpoint(EndpointUriParser.Parse($"kafka://orders?brokers=x:9092&{query}"))
            .CreateProducer();

    private static Message<string, byte[]> Record() => new() { Value = [1], Headers = new Headers() };

    [Fact]
    public void The_override_topic_wins_over_the_endpoint_topic_and_is_removed()
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = "audit";

        var target = Producer().ResolveTarget(exchange, Record());

        target.Topic.Should().Be("audit");
        exchange.In.Headers.Should().NotContainKey(KafkaHeaders.OverrideTopic, "Camel removes it so it does not travel further");
    }

    [Fact]
    public void Without_the_override_the_endpoint_topic_is_used_and_the_record_keeps_no_timestamp()
    {
        var record = Record();

        var target = Producer().ResolveTarget(new Exchange(new Message("x")), record);

        target.Topic.Should().Be("orders");
        record.Timestamp.Type.Should().Be(TimestampType.NotAvailable, "the client stamps it at send time");
    }

    [Fact]
    public void The_override_topic_and_the_partition_key_go_together()
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = "audit";
        exchange.In.Headers[KafkaHeaders.PartitionKey] = 2;

        Producer().ResolveTarget(exchange, Record()).Should().Be(new KafkaTarget("audit", 2));
    }

    [Fact]
    public void The_override_timestamp_becomes_the_record_timestamp_and_is_removed()
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTimestamp] = 1_700_000_000_123L;
        var record = Record();

        Producer().ResolveTarget(exchange, record);

        record.Timestamp.UnixTimestampMs.Should().Be(1_700_000_000_123L);
        record.Timestamp.Type.Should().Be(TimestampType.CreateTime);
        exchange.In.Headers.Should().NotContainKey(KafkaHeaders.OverrideTimestamp);
    }

    [Fact]
    public void A_null_override_is_absent_and_is_removed()
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = null;
        exchange.In.Headers[KafkaHeaders.OverrideTimestamp] = null;
        var record = Record();

        Producer().ResolveTarget(exchange, record).Topic.Should().Be("orders");

        record.Timestamp.Type.Should().Be(TimestampType.NotAvailable);
        exchange.In.Headers.Should().NotContainKey(KafkaHeaders.OverrideTopic).And.NotContainKey(KafkaHeaders.OverrideTimestamp);
    }

    [Theory]
    [InlineData(42)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_override_topic_that_is_not_a_topic_name_is_refused_naming_the_header(object value)
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTopic] = value;

        var act = () => Producer().ResolveTarget(exchange, Record());

        act.Should().Throw<ArgumentException>()
            .WithMessage($"The {KafkaHeaders.OverrideTopic} header must be a topic name*Nothing was sent.*");
    }

    public static TheoryData<object, long> Timestamps => new()
    {
        { 1_700_000_000_123L, 1_700_000_000_123L },
        { 5, 5L },
        { " 1700000000123 ", 1_700_000_000_123L },
        { new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.FromHours(3)), new DateTimeOffset(2026, 11, 19, 9, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() },
        { new DateTime(2026, 11, 19, 9, 0, 0, DateTimeKind.Utc), new DateTimeOffset(2026, 11, 19, 9, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() },
    };

    [Theory]
    [MemberData(nameof(Timestamps))]
    public void The_override_timestamp_takes_epoch_milliseconds_or_a_date(object value, long expected)
        => KafkaPartitions.TimestampFromHeader(value).Should().Be(expected);

    [Fact]
    public void A_local_date_is_read_as_local_time()
    {
        var local = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Local);

        KafkaPartitions.TimestampFromHeader(local).Should().Be(new DateTimeOffset(local).ToUnixTimeMilliseconds());
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData("-5")]
    [InlineData("yesterday")]
    [InlineData("1.5")]
    [InlineData(1.5)]
    [InlineData("")]
    public void An_override_timestamp_that_is_not_one_is_refused_naming_the_header(object value)
    {
        var exchange = new Exchange(new Message("x"));
        exchange.In.Headers[KafkaHeaders.OverrideTimestamp] = value;

        var act = () => Producer().ResolveTarget(exchange, Record());

        act.Should().Throw<ArgumentException>()
            .WithMessage($"The {KafkaHeaders.OverrideTimestamp} header must be milliseconds since the Unix epoch or a date*Nothing was sent.*");
    }

    [Fact]
    public void A_record_kept_for_a_later_send_keeps_its_timestamp()
    {
        // The deferred and the Kafka-transaction paths send a copy of the record at commit.
        var record = Record();
        record.Timestamp = new Timestamp(1_700_000_000_123L, TimestampType.CreateTime);

        KafkaSendAction.CloneMessage(record).Timestamp.Should().Be(record.Timestamp);
    }

    [Fact]
    public void The_override_headers_have_camels_names()
    {
        KafkaHeaders.OverrideTopic.Should().Be("CamelKafkaOverrideTopic");
        KafkaHeaders.OverrideTimestamp.Should().Be("CamelKafkaOverrideTimestamp");
    }
}
