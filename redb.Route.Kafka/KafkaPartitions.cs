using System.Globalization;
using Confluent.Kafka;

namespace redb.Route.Kafka;

/// <summary>
/// The partition of a sent record: reading it from the <see cref="KafkaHeaders.PartitionKey"/> header, and producing to
/// it. A value that is not a partition number, and a partition the topic does not have, are refused with words that name
/// them; nothing goes to partition 0, or to the partitioner, in their place.
/// </summary>
internal static class KafkaPartitions
{
    /// <summary>
    /// The partition a header value names: an integer type, or a whole-number text read without culture. A negative
    /// number, a fraction, an empty or other text is refused.
    /// </summary>
    public static int FromHeader(object? value)
    {
        long? number = value switch
        {
            int i => i,
            long l => l,
            short s => s,
            byte b => b,
            sbyte sb => sb,
            ushort us => us,
            uint ui => ui,
            string text when long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
                => parsed,
            _ => null,
        };
        if (number is null or < 0 or > int.MaxValue)
            throw new ArgumentException(
                $"The {KafkaHeaders.PartitionKey} header must be a partition number, 0 or more; it is " +
                $"{(value is null ? "null" : $"'{value}' ({value.GetType().Name})")}. Nothing was sent.",
                KafkaHeaders.PartitionKey);
        return (int)number.Value;
    }

    /// <summary>The topic a <see cref="KafkaHeaders.OverrideTopic"/> value names: a non-empty text; anything else is refused.</summary>
    public static string TopicFromHeader(object value)
        => value is string { Length: > 0 } topic && !string.IsNullOrWhiteSpace(topic)
            ? topic
            : throw new ArgumentException(
                $"The {KafkaHeaders.OverrideTopic} header must be a topic name; it is '{value}' ({value.GetType().Name}). Nothing was sent.",
                KafkaHeaders.OverrideTopic);

    /// <summary>
    /// The record timestamp a <see cref="KafkaHeaders.OverrideTimestamp"/> value names, in milliseconds since the Unix epoch
    /// (Camel converts it to a <c>Long</c>): an integer, a whole-number text, a <see cref="DateTimeOffset"/> or a
    /// <see cref="DateTime"/> (a local or unspecified one read as local time). A negative number or anything else is refused.
    /// </summary>
    public static long TimestampFromHeader(object value)
    {
        long? ms = value switch
        {
            long l => l,
            int i => i,
            string text when long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) => parsed,
            DateTimeOffset dto => dto.ToUnixTimeMilliseconds(),
            DateTime dt => new DateTimeOffset(dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Local)).ToUnixTimeMilliseconds(),
            _ => null,
        };
        if (ms is null or < 0)
            throw new ArgumentException(
                $"The {KafkaHeaders.OverrideTimestamp} header must be milliseconds since the Unix epoch or a date; it is '{value}' " +
                $"({value.GetType().Name}). Nothing was sent.", KafkaHeaders.OverrideTimestamp);
        return ms.Value;
    }

    /// <summary>
    /// Produces <paramref name="message"/> to <paramref name="partition"/> of <paramref name="topic"/>, or to the topic
    /// (Kafka's partitioner, by the key) when there is no partition. A partition the topic does not have is refused by the
    /// client; the refusal is rethrown naming the topic and the partition.
    /// </summary>
    public static async Task<DeliveryResult<string, byte[]>> ProduceAsync(IProducer<string, byte[]> producer, string topic,
        Message<string, byte[]> message, int? partition, CancellationToken ct)
    {
        if (partition is not { } p)
            return await producer.ProduceAsync(topic, message, ct).ConfigureAwait(false);
        try
        {
            return await producer.ProduceAsync(new TopicPartition(topic, new Partition(p)), message, ct).ConfigureAwait(false);
        }
        catch (ProduceException<string, byte[]> ex) when (ex.Error.Code == ErrorCode.Local_UnknownPartition)
        {
            throw new InvalidOperationException(
                $"Kafka topic '{topic}' has no partition {p}: the record was not sent. Check {KafkaHeaders.PartitionKey} " +
                "or the endpoint's partitionKey against the topic's partition count.", ex);
        }
    }
}
