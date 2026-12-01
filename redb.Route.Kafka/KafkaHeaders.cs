namespace redb.Route.Kafka;

/// <summary>
/// The headers of the Kafka component, with Apache Camel's names and types (<c>KafkaConstants</c> of camel-kafka), so a
/// route written for Camel reads and sets them unchanged. None of them goes on the wire:
/// <see cref="KafkaHeaderFilterStrategy"/> keeps every <c>Camel*</c> header off a sent record, as Camel's does.
/// </summary>
public static class KafkaHeaders
{
    // ── Set by the consumer on every record (Camel's KafkaRecordProcessor.setupExchangeMessage) ──

    /// <summary>The topic of the consumed record (<c>KafkaConstants.TOPIC</c>), a <see cref="string"/>.</summary>
    public const string Topic = "CamelKafkaTopic";

    /// <summary>The partition the record was stored in (<c>KafkaConstants.PARTITION</c>), an <see cref="int"/>.</summary>
    public const string Partition = "CamelKafkaPartition";

    /// <summary>The offset of the record in its partition (<c>KafkaConstants.OFFSET</c>), a <see cref="long"/>.</summary>
    public const string Offset = "CamelKafkaOffset";

    /// <summary>
    /// The record's timestamp (<c>KafkaConstants.TIMESTAMP</c>), a <see cref="long"/> of milliseconds since the Unix epoch,
    /// as Kafka and Camel give it. Not set when the record carries none.
    /// </summary>
    public const string Timestamp = "CamelKafkaTimestamp";

    /// <summary>
    /// The record's headers as Kafka gave them (<c>KafkaConstants.HEADERS</c>): the <c>Confluent.Kafka.Headers</c> of the
    /// record, with their raw bytes. The same headers, as text and as the strategy lets them in, are message headers too.
    /// </summary>
    public const string Headers = "CamelKafkaHeaders";

    // ── Set by the consumer, read by the producer ──

    /// <summary>
    /// The key of the record (<c>KafkaConstants.KEY</c>), a <see cref="string"/>. Consumer: the key of the consumed record,
    /// when it has one. Producer: the key of the sent record when the endpoint's <c>key</c> option is not set, which takes
    /// precedence, as in Camel; a route passing records on keeps their keys.
    /// </summary>
    public const string Key = "CamelKafkaKey";

    // ── Read by the producer ──

    /// <summary>
    /// The partition a sent record goes to, per message (<c>KafkaConstants.PARTITION_KEY</c>): an integer, or a
    /// whole-number text. The endpoint's <c>partitionKey</c> option takes precedence over it, as in Camel.
    /// </summary>
    public const string PartitionKey = "CamelKafkaPartitionKey";

    /// <summary>
    /// The topic a sent record goes to instead of the endpoint's, per message (<c>KafkaConstants.OVERRIDE_TOPIC</c>): a
    /// <see cref="string"/>. The producer removes it from the message, so it does not travel further.
    /// </summary>
    public const string OverrideTopic = "CamelKafkaOverrideTopic";

    /// <summary>
    /// The timestamp of a sent record, per message (<c>KafkaConstants.OVERRIDE_TIMESTAMP</c>): milliseconds since the Unix
    /// epoch as a <see cref="long"/> (or a whole-number text), or a <see cref="DateTimeOffset"/> or <see cref="DateTime"/>.
    /// The producer removes it from the message.
    /// </summary>
    public const string OverrideTimestamp = "CamelKafkaOverrideTimestamp";

    // ── Set by the producer ──

    /// <summary>
    /// With <c>recordMetadata=true</c>, the metadata of what the producer sent (<c>KafkaConstants.KAFKA_RECORD_META</c>): a
    /// <c>List&lt;KafkaRecordMetadata&gt;</c>, one entry per sent record (a list body gives one per element), as Camel's
    /// list of <c>RecordMetadata</c>.
    /// </summary>
    public const string RecordMeta = "CamelKafkaRecordMeta";
}

/// <summary>
/// The metadata of one sent record, the fields of Kafka's <c>RecordMetadata</c> that Camel puts in
/// <see cref="KafkaHeaders.RecordMeta"/>: its topic, partition, offset and timestamp (milliseconds since the Unix epoch,
/// the record's timestamp as the broker stored it).
/// </summary>
public sealed record KafkaRecordMetadata(string Topic, int Partition, long Offset, long Timestamp);
