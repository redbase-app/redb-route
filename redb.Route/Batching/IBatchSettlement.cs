using redb.Route.Abstractions;

namespace redb.Route.Batching;

/// <summary>
/// How a broker settles the messages of a batch: the one part of batch mode that differs by broker. Kafka settles by
/// position (the last offset of each partition covers the earlier ones); the other brokers settle each message (a
/// delivery tag, a receipt, a lock token). <see cref="BatchDispatcher{TItem}"/> calls exactly one of
/// <see cref="AcceptAsync"/>, <see cref="RejectAsync"/> or <see cref="ReturnAsync"/> per batch, once the route has
/// returned.
/// </summary>
public interface IBatchSettlement<TItem>
{
    /// <summary>
    /// Called after the batch exchange is built and before the route runs, with the scope the route runs in: a
    /// transport that offers its settlement to the route (Kafka's offsets to a transaction) does it here, a transport that
    /// settles on receipt (an automatic acknowledgement) settles here. The returned object, when there is one, is
    /// disposed once the route has returned, before the outcome is settled.
    /// </summary>
    ValueTask<IDisposable?> BeforeRouteAsync(IExchange batch, IReadOnlyList<TItem> items, CancellationToken ct);

    /// <summary>The route succeeded: settle every message as consumed.</summary>
    ValueTask AcceptAsync(IExchange batch, IReadOnlyList<TItem> items, CancellationToken ct);

    /// <summary>
    /// The route failed: settle the messages by the connector's rule for a failed single message, applied to every
    /// message of the batch (Kafka: <c>breakOnFirstError</c>; RabbitMQ: retries, then reject without requeue).
    /// </summary>
    ValueTask RejectAsync(IExchange batch, IReadOnlyList<TItem> items, Exception failure, CancellationToken ct);

    /// <summary>
    /// The batch did not run to an outcome: the consumer stopped while collecting it, or cancelled it while it ran.
    /// Give every message back to the broker unsettled, so it is delivered again.
    /// </summary>
    ValueTask ReturnAsync(IReadOnlyList<TItem> items, CancellationToken ct);
}
