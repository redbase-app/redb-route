using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Processors;
using AwesomeAssertions;

namespace redb.Route.Tests.Processors;

public class StreamingSplitterProcessorTests
{
    [Fact]
    public async Task Process_SplitsAsyncEnumerable_IntoIndividualExchanges()
    {
        var parts = new ConcurrentBag<object?>();
        var target = new DelegateProcessor(ex => parts.Add(ex.In.Body));

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable("a", "b", "c"),
            target);

        await splitter.Process(new Exchange(new Message("source"))).ConfigureAwait(false);

        parts.Should().HaveCount(3);
        parts.Should().Contain("a").And.Contain("b").And.Contain("c");
    }

    [Fact]
    public async Task Process_EmptyEnumerable_ZeroExchanges()
    {
        var callCount = 0;
        var target = new DelegateProcessor(_ => Interlocked.Increment(ref callCount));

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>(),
            target);

        var exchange = new Exchange(new Message("source"));
        await splitter.Process(exchange).ConfigureAwait(false);

        callCount.Should().Be(0);
        exchange.Properties["CamelSplitSize"].Should().Be(0);
    }

    [Fact]
    public async Task Process_SetsSplitMetadataProperties_SizeOnTheLastPartOnly()
    {
        var seen = new List<(int Index, bool Complete, bool HasSize, int Size, bool HasHeader)>();
        var target = new DelegateProcessor(ex => seen.Add((
            ex.GetProperty<int>(ExchangePropertyKeys.SplitIndex),
            ex.GetProperty<bool>(ExchangePropertyKeys.SplitComplete),
            ex.Properties.ContainsKey(ExchangePropertyKeys.SplitSize),
            ex.GetProperty<int>(ExchangePropertyKeys.SplitSize),
            ex.In.Headers.Keys.Any(k => k.StartsWith("CamelSplit", StringComparison.Ordinal)))));

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>(1, 2, 3),
            target);

        await splitter.Process(new Exchange(new Message("source"))).ConfigureAwait(false);

        seen.Should().Equal((0, false, false, 0, false), (1, false, false, 0, false), (2, true, true, 3, false));
    }

    [Fact]
    public async Task Process_MessageElement_BecomesThePartMessage_WithoutParentHeaders()
    {
        var element = new Message("record");
        element.Headers["key"] = "k1";
        var seen = new List<(object? Body, string? Key, bool HasParentHeader)>();
        var target = new DelegateProcessor(ex =>
        {
            seen.Add((ex.In.Body, ex.In.GetHeader<string>("key"), ex.In.Headers.ContainsKey("parent")));
            ex.In.Headers["key"] = "changed";
        });

        var splitter = new StreamingSplitterProcessor(_ => ToAsyncEnumerable<IMessage>(element), target);

        var parent = new Message("source");
        parent.Headers["parent"] = "p";
        await splitter.Process(new Exchange(parent)).ConfigureAwait(false);

        seen.Should().Equal(((object?)"record", "k1", false));
        element.Headers["key"].Should().Be("k1");
    }

    [Fact]
    public async Task Process_SetsSplitSize()
    {
        var target = new DelegateProcessor(_ => { });
        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("a", "b", "c"),
            target);

        var exchange = new Exchange(new Message("source"));
        await splitter.Process(exchange).ConfigureAwait(false);

        exchange.Properties["CamelSplitSize"].Should().Be(3);
    }

    [Fact]
    public async Task Process_CopiesOriginalHeaders()
    {
        var capturedHeaders = new ConcurrentBag<string>();
        var target = new DelegateProcessor(ex =>
            capturedHeaders.Add((string)ex.In.Headers["OriginalKey"]!));

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("x"),
            target);

        var msg = new Message("source");
        msg.Headers["OriginalKey"] = "OriginalValue";
        await splitter.Process(new Exchange(msg)).ConfigureAwait(false);

        capturedHeaders.Should().ContainSingle().Which.Should().Be("OriginalValue");
    }

    [Fact]
    public async Task StopOnException_True_StopsOnFirstError()
    {
        var processedCount = 0;
        var target = new DelegateProcessor(ex =>
        {
            Interlocked.Increment(ref processedCount);
            if ((string)ex.In.Body! == "b")
                throw new InvalidOperationException("fail on b");
        });

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("a", "b", "c"),
            target,
            stopOnException: true);

        var exchange = new Exchange(new Message("source"));
        var act = () => splitter.Process(exchange);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("fail on b").ConfigureAwait(false);

        processedCount.Should().BeLessThanOrEqualTo(2);
        exchange.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task StopOnException_False_ContinuesToEnd()
    {
        var processedParts = new ConcurrentBag<string>();
        var target = new DelegateProcessor(ex =>
        {
            var body = (string)ex.In.Body!;
            processedParts.Add(body);
            if (body == "b")
                throw new InvalidOperationException("fail on b");
        });

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("a", "b", "c"),
            target,
            stopOnException: false);

        var exchange = new Exchange(new Message("source"));
        await splitter.Process(exchange).ConfigureAwait(false);

        processedParts.Should().HaveCount(3);
        processedParts.Should().Contain("a").And.Contain("b").And.Contain("c");
    }

    [Fact]
    public async Task Cancellation_StopsProcessing()
    {
        using var cts = new CancellationTokenSource();
        var processedCount = 0;
        var target = new DelegateProcessor(ex =>
        {
            if (Interlocked.Increment(ref processedCount) == 2)
                cts.Cancel();
        });

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("a", "b", "c", "d", "e"),
            target);

        var act = () => splitter.Process(new Exchange(new Message("source")), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>().ConfigureAwait(false);
    }

    [Fact]
    public async Task IsStopped_BreaksSplitLoop()
    {
        var processedCount = 0;
        var exchange = new Exchange(new Message("source"));

        var target = new DelegateProcessor(ex =>
        {
            Interlocked.Increment(ref processedCount);
            if ((string)ex.In.Body! == "b")
                exchange.Stop(); // stop the parent exchange
        });

        var splitter = new StreamingSplitterProcessor(
            _ => ToAsyncEnumerable<object>("a", "b", "c", "d", "e"),
            target);

        await splitter.Process(exchange).ConfigureAwait(false);

        // "a" processed, then "b" stops parent → loop breaks before "c"
        processedCount.Should().BeLessThanOrEqualTo(2);
    }

    private static async IAsyncEnumerable<object?> ToAsyncEnumerable<T>(
        T[] items,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return item;
        }
    }

    private static IAsyncEnumerable<object?> ToAsyncEnumerable<T>(params T[] items)
        => ToAsyncEnumerable(items, CancellationToken.None);
}
