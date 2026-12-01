using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Telemetry;

namespace redb.Route.Processors;

/// <summary>
/// Splits a single exchange into multiple exchanges using an async enumerable (streaming).
/// Each part is processed one at a time without buffering the entire collection.
/// No parallel mode or aggregation — streaming and buffering are opposing strategies.
/// </summary>
internal sealed class StreamingSplitterProcessor : IProcessor
{
    private readonly Func<IExchange, IAsyncEnumerable<object?>> _splitter;
    private readonly IProcessor _target;
    private readonly bool _stopOnException;

    /// <summary>Creates a streaming splitter processor.</summary>
    /// <param name="splitter">Function that produces an async enumerable of body parts.</param>
    /// <param name="target">Processor to handle each split exchange.</param>
    /// <param name="stopOnException">Whether to stop on the first exception.</param>
    internal StreamingSplitterProcessor(
        Func<IExchange, IAsyncEnumerable<object?>> splitter,
        IProcessor target,
        bool stopOnException = true)
    {
        ArgumentNullException.ThrowIfNull(splitter);
        ArgumentNullException.ThrowIfNull(target);
        _splitter = splitter;
        _target = target;
        _stopOnException = stopOnException;
    }

    /// <inheritdoc />
    public async Task Process(IExchange exchange, CancellationToken ct = default)
    {
        var index = 0;
        Exception? firstException = null;

        // One part is read ahead: whether a part is the last one (CamelSplitComplete) is known only once the next
        // read finds nothing, as Camel's streaming split asks its iterator.
        await using var parts = _splitter(exchange).WithCancellation(ct).ConfigureAwait(false).GetAsyncEnumerator();
        var hasPart = await parts.MoveNextAsync();

        while (hasPart)
        {
            if (exchange.IsStopped) break;

            var part = parts.Current;
            hasPart = await parts.MoveNextAsync();
            var complete = !hasPart;

            var splitExchange = SplitterProcessor.CreateSplitExchange(
                exchange, part, index, complete ? index + 1 : null, complete, linked: true);

            try
            {
                await _target.Process(splitExchange, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                firstException ??= ex;
                if (_stopOnException)
                {
                    exchange.Exception = ex;
                    break;
                }
            }
            finally
            {
                if (splitExchange is IAsyncDisposable d)
                    await d.DisposeAsync().ConfigureAwait(false);
            }

            index++;
        }

        exchange.Properties[ExchangePropertyKeys.SplitSize] = index;
        ProcessorMetrics.SplitterParts.Add(index);

        if (firstException != null && _stopOnException)
            throw firstException;
    }
}
