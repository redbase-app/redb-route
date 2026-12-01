namespace redb.Route.Abstractions;

/// <summary>
/// Names of the exchange properties the EIP processors set, as Apache Camel's <c>ExchangePropertyKey</c>. They are
/// properties of the exchange, not message headers: they never travel to a broker with the message. Read them with
/// <c>exchange.GetProperty&lt;T&gt;(name)</c> in C# and <c>${property.CamelSplitIndex}</c> in the expression language.
/// </summary>
public static class ExchangePropertyKeys
{
    /// <summary>
    /// Id of the exchange this one was copied from: set by Split and Multicast on every copy they make.
    /// </summary>
    public const string CorrelationId = "CamelCorrelationId";

    /// <summary>Endpoint URI the exchange is being sent to, set by <c>interceptSendToEndpoint</c>.</summary>
    public const string ToEndpoint = "CamelToEndpoint";

    /// <summary>Zero-based index of the part in a Split.</summary>
    public const string SplitIndex = "CamelSplitIndex";

    /// <summary>
    /// Number of parts in a Split. A streaming Split knows it only at the end: the last part carries it, and the
    /// parent exchange carries it after the Split.
    /// </summary>
    public const string SplitSize = "CamelSplitSize";

    /// <summary>Whether this is the last part of a Split.</summary>
    public const string SplitComplete = "CamelSplitComplete";

    /// <summary>Zero-based index of the current iteration of a Loop.</summary>
    public const string LoopIndex = "CamelLoopIndex";

    /// <summary>Number of iterations of a counted Loop (absent on a <c>doWhile</c> loop).</summary>
    public const string LoopSize = "CamelLoopSize";

    /// <summary>Zero-based index of the branch in a Multicast.</summary>
    public const string MulticastIndex = "CamelMulticastIndex";

    /// <summary>Whether this is the last branch of a Multicast.</summary>
    public const string MulticastComplete = "CamelMulticastComplete";

    /// <summary>Number of exchanges an Aggregate combined into the completed one.</summary>
    public const string AggregatedSize = "CamelAggregatedSize";

    /// <summary>What completed the aggregation: <c>size</c>, <c>timeout</c>, <c>predicate</c>, <c>interval</c>, <c>force</c>.</summary>
    public const string AggregatedCompletedBy = "CamelAggregatedCompletedBy";

    /// <summary>Correlation key of the completed aggregation.</summary>
    public const string AggregatedCorrelationKey = "CamelAggregatedCorrelationKey";

    /// <summary>Endpoint URI a Recipient List sends this copy to.</summary>
    public const string RecipientListEndpoint = "CamelRecipientListEndpoint";

    /// <summary>Endpoint URI the current step of a Routing Slip sends to.</summary>
    public const string SlipEndpoint = "CamelSlipEndpoint";

    /// <summary>Set to <c>true</c> by the Idempotent Consumer on a duplicate it lets through.</summary>
    public const string DuplicateMessage = "CamelDuplicateMessage";
}
