namespace redb.Route.RabbitMQ;

/// <summary>
/// A send the broker did not take within the endpoint's <c>confirmTimeout</c>: no publisher confirm (or, for a
/// transacted block, no <c>commit-ok</c>) came in time, typically because the broker blocks its publishers under a memory
/// or disk alarm. Every publish path throws it, so one <c>OnException&lt;RabbitMQPublishTimeoutException&gt;</c> covers
/// them all; it is a <see cref="TimeoutException"/>, so a handler for that type takes it too.
/// <para>The message may still reach the queue later, when the broker resumes.</para>
/// </summary>
public sealed class RabbitMQPublishTimeoutException : TimeoutException
{
    /// <summary>Creates the exception for a send that timed out.</summary>
    public RabbitMQPublishTimeoutException(string exchange, string routingKey, TimeSpan timeout, Exception? innerException = null)
        : base(
            $"RabbitMQ: the broker did not confirm the send within {timeout.TotalMilliseconds:0} ms " +
            $"(exchange='{exchange}', routingKey='{routingKey}'); a blocked broker (memory or disk alarm) is the usual cause.",
            innerException)
    {
        Exchange = exchange;
        RoutingKey = routingKey;
        Timeout = timeout;
    }

    /// <summary>The exchange the message was published to; empty for the default exchange.</summary>
    public string Exchange { get; }

    /// <summary>The routing key of the send.</summary>
    public string RoutingKey { get; }

    /// <summary>The endpoint's confirm timeout that expired.</summary>
    public TimeSpan Timeout { get; }
}
