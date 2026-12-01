using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Telemetry;

namespace redb.Route.Batching;

/// <summary>What became of a dispatched batch.</summary>
public enum BatchOutcome
{
    /// <summary>The route succeeded; the batch was accepted.</summary>
    Accepted,

    /// <summary>The route failed; the batch was settled by the connector's failure rule.</summary>
    Rejected,

    /// <summary>The consumer was cancelled while the route ran; the batch was given back to the broker.</summary>
    Returned,
}

/// <summary>
/// Runs a collected batch through the route, one implementation for every broker: it builds the batch exchange
/// (InOnly, body a <see cref="List{T}"/> of <see cref="IMessage"/>, one message per broker message, even for a batch of
/// one), runs the route once, and settles the batch once after the route has returned, through the connector's
/// <see cref="IBatchSettlement{TItem}"/>.
/// </summary>
public sealed class BatchDispatcher<TItem>
{
    private readonly IProcessor _processor;
    private readonly IBatchSettlement<TItem> _settlement;
    private readonly Func<TItem, IExchange, IMessage> _toMessage;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IReadOnlyCollection<string> _sharedHeaders;

    /// <summary>Creates a dispatcher for one consumer.</summary>
    /// <param name="processor">The route.</param>
    /// <param name="settlement">How the connector settles a batch.</param>
    /// <param name="toMessage">
    /// One broker message into a message, built as the connector builds a single message's, so a destination gives one
    /// message shape in both modes. The exchange is the batch exchange, for header filtering.
    /// </param>
    /// <param name="scopeFactory">The endpoint's scope factory, for the batch exchange's DI scope.</param>
    /// <param name="sharedHeaders">
    /// Transport headers set on the batch message when every message of the batch carries the same value, as Camel's
    /// <c>CamelKafkaTopic</c> on a batch (a topic, a queue, a partition).
    /// </param>
    public BatchDispatcher(IProcessor processor, IBatchSettlement<TItem> settlement, Func<TItem, IExchange, IMessage> toMessage,
        IServiceScopeFactory? scopeFactory, IReadOnlyCollection<string> sharedHeaders)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _settlement = settlement ?? throw new ArgumentNullException(nameof(settlement));
        _toMessage = toMessage ?? throw new ArgumentNullException(nameof(toMessage));
        _scopeFactory = scopeFactory;
        _sharedHeaders = sharedHeaders ?? throw new ArgumentNullException(nameof(sharedHeaders));
    }

    /// <summary>
    /// Runs <paramref name="items"/> through the route and settles them. A failure of the route is not thrown: it marks
    /// <paramref name="span"/>, and the batch is settled by the connector's failure rule. Only a cancellation by
    /// <paramref name="processingCt"/> is thrown, after the batch has been given back.
    /// </summary>
    public async Task<BatchOutcome> DispatchAsync(IReadOnlyList<TItem> items, TransportSpan span, CancellationToken processingCt)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("A batch has at least one message.", nameof(items));

        var exchange = CreateExchange(items);
        try
        {
            Exception? failure;
            try
            {
                var scope = await _settlement.BeforeRouteAsync(exchange, items, processingCt).ConfigureAwait(false);
                try
                {
                    await _processor.Process(exchange, processingCt).ConfigureAwait(false);
                }
                finally
                {
                    scope?.Dispose();
                }
                failure = ExchangeFailureExtensions.FailureOf(exchange);
            }
            catch (OperationCanceledException) when (processingCt.IsCancellationRequested)
            {
                await _settlement.ReturnAsync(items, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (failure is not null)
            {
                span.Activity.RecordFailure(failure);
                await _settlement.RejectAsync(exchange, items, failure, CancellationToken.None).ConfigureAwait(false);
                return BatchOutcome.Rejected;
            }

            await _settlement.AcceptAsync(exchange, items, CancellationToken.None).ConfigureAwait(false);
            return BatchOutcome.Accepted;
        }
        finally
        {
            await exchange.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Builds the batch exchange: InOnly, body a list of one message per broker message.</summary>
    internal Exchange CreateExchange(IReadOnlyList<TItem> items)
    {
        var batchMessage = new Message();
        var exchange = Exchange.Create(batchMessage, _scopeFactory);
        exchange.Pattern = ExchangePattern.InOnly;

        var messages = new List<IMessage>(items.Count);
        foreach (var item in items)
            messages.Add(_toMessage(item, exchange));
        batchMessage.Body = messages;

        foreach (var header in _sharedHeaders)
        {
            if (SharedValue(messages, header, out var value))
                batchMessage.Headers[header] = value;
        }
        return exchange;
    }

    private static bool SharedValue(List<IMessage> messages, string header, out object? value)
    {
        value = null;
        for (var i = 0; i < messages.Count; i++)
        {
            if (!messages[i].Headers.TryGetValue(header, out var current))
                return false;
            if (i == 0)
                value = current;
            else if (!Equals(value, current))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The receive span of a batch: a root of its own (its messages come from different senders and traces, none of
    /// them is its parent), linked to the context of every message that carries one, with the batch size as
    /// <c>messaging.batch.message_count</c>.
    /// </summary>
    public static TransportSpan StartSpan(IRouteContext? context, string name, string systemValue, string endpointUri,
        string? destination, IEnumerable<ActivityContext> senders, int count)
    {
        ArgumentNullException.ThrowIfNull(senders);
        var links = new List<ActivityLink>();
        foreach (var sender in senders)
        {
            if (sender != default)
                links.Add(new ActivityLink(sender));
        }

        var span = RouteTelemetryExtensions.StartConsumerSpan<object?>(
            context, name, ActivityKind.Consumer, "messaging.system", systemValue, endpointUri,
            carrier: null, static (_, _) => null, destination: destination, operation: "receive", links: links);
        span.Activity?.SetTag("messaging.batch.message_count", count);
        return span;
    }
}
