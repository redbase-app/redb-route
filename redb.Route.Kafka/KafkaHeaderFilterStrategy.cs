using redb.Route.Abstractions;

namespace redb.Route.Kafka;

/// <summary>
/// The default <see cref="IHeaderFilterStrategy"/> of the Kafka component, Apache Camel's
/// <c>KafkaHeaderFilterStrategy</c>: a header whose name starts with <c>Camel</c>, <c>camel</c>, <c>org.apache.camel.</c>
/// or <c>kafka.</c> is neither sent on a record nor taken from one. An endpoint's <c>headerFilterStrategy=#name</c>
/// replaces it; derive from it to add to it.
/// <para>
/// So the component's own <see cref="KafkaHeaders"/> (all <c>CamelKafka*</c>) never reach the next hop, and a record
/// that carries such a name cannot set them: the consumer sets them itself, whatever the strategy says. A sent header goes
/// as its text, a null value as an empty one. A record's <c>content-type</c> header is the exchange's content type either
/// way (the producer writes it from the exchange, the consumer reads it into the exchange).
/// </para>
/// </summary>
public class KafkaHeaderFilterStrategy : IHeaderFilterStrategy
{
    /// <summary>The default strategy of a Kafka endpoint.</summary>
    public static KafkaHeaderFilterStrategy Default { get; } = new();

    /// <summary>The prefixes Camel's strategy filters, in and out: its own (<c>CAMEL_FILTER_STARTS_WITH</c>) and <c>kafka.</c>.</summary>
    private static readonly string[] FilteredPrefixes = ["Camel", "camel", "org.apache.camel.", "kafka."];

    /// <summary>Whether <paramref name="name"/> starts with one of the prefixes Camel's strategy filters.</summary>
    protected static bool IsFiltered(string name)
    {
        foreach (var prefix in FilteredPrefixes)
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <inheritdoc />
    public virtual bool FilterOutgoing(string name, object? value, IExchange exchange) => IsFiltered(name);

    /// <inheritdoc />
    public virtual bool FilterIncoming(string name, object? value, IExchange exchange) => IsFiltered(name);
}
