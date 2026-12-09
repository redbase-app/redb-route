using redb.Route.Abstractions;
using redb.Route.Telemetry;

namespace redb.Route.Core;

/// <summary>
/// How a consumer base runs one exchange through its route, shared by <see cref="DrainableConsumer"/> and
/// <see cref="PushConsumer"/>: what escapes the pipeline goes on the exchange, the consumer's own stop passes through,
/// and a failure marks the receive span.
/// </summary>
internal static class ExchangeProcessing
{
    /// <summary>
    /// Runs <paramref name="exchange"/> through <paramref name="processor"/>. The route's own error handling
    /// (OnException, DeadLetterChannel) runs inside the pipeline, and a failure it did not handle stays on the exchange;
    /// what escapes is put on the exchange too, so the consumer decides on a failed route rather than a clean one, and is
    /// returned for the consumer's log line. A cancellation of <paramref name="processingCt"/> (the consumer's stop) is
    /// rethrown.
    /// </summary>
    /// <returns>The exception that escaped the pipeline, or <c>null</c>.</returns>
    internal static async Task<Exception?> RunAsync(IProcessor processor, IExchange exchange, CancellationToken processingCt)
    {
        try
        {
            await processor.Process(exchange, processingCt).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (processingCt.IsCancellationRequested)
        {
            throw; // shutdown: the consumer ends this delivery
        }
        catch (Exception ex)
        {
            exchange.Exception ??= ex;
            return ex;
        }
    }

    /// <summary>
    /// Whether the route failed: a failure is on the exchange, not handled, and it is not the cancellation of the
    /// consumer's own stop (any other cancellation, an HttpClient timeout inside the route, is a failure).
    /// </summary>
    internal static bool Failed(IExchange exchange, CancellationToken processingCt)
        => exchange.Exception is { } failure && !exchange.ExceptionHandled
           && (failure is not OperationCanceledException || !processingCt.IsCancellationRequested);

    /// <summary>Marks <paramref name="span"/> failed when <see cref="Failed"/> says the route failed.</summary>
    internal static void RecordFailure(IExchange exchange, TransportSpan span, CancellationToken processingCt)
    {
        if (Failed(exchange, processingCt))
            RouteTelemetryExtensions.RecordFailure(span.Activity, exchange.Exception!);
    }
}
