using Microsoft.Extensions.Logging;
using redb.Route.Core;

namespace redb.Route.Tests.Core;

/// <summary>
/// The force-cancel at the end of a drain runs the callbacks the route put on the processing token; one that throws is
/// logged as a warning naming the consumer, and the drain returns, so the consumer's stop goes on to the end.
/// </summary>
public sealed class InflightDrainGuardTests
{
    private sealed class Lines : ILogger
    {
        public List<(LogLevel Level, string Text, Exception? Exception)> Logged { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Logged) Logged.Add((logLevel, formatter(state, exception), exception));
        }
    }

    [Fact]
    public async Task A_callback_that_throws_on_the_force_cancel_is_logged_and_the_drain_returns()
    {
        using var guard = new InflightDrainGuard { DrainTimeout = TimeSpan.FromMilliseconds(100) };
        guard.Start();
        guard.Increment();
        guard.ProcessingToken.Register(() => throw new InvalidOperationException("a callback of the route fails"));
        var log = new Lines();

        await guard.DrainAsync(CancellationToken.None, log, "tcp:orders");

        guard.ProcessingToken.IsCancellationRequested.Should().BeTrue("the exchange in flight was cancelled");
        log.Logged.Should().Contain(l => l.Level == LogLevel.Warning && l.Text.Contains("tcp:orders")
                                         && l.Exception != null && l.Exception.ToString().Contains("a callback of the route fails"));
    }

    [Fact]
    public async Task The_callers_own_cancellation_still_ends_the_drain_as_before()
    {
        using var guard = new InflightDrainGuard { DrainTimeout = TimeSpan.FromSeconds(30) };
        guard.Start();
        guard.Increment();
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await guard.DrainAsync(caller.Token);

        guard.ProcessingToken.IsCancellationRequested.Should().BeTrue("a drain given up on the caller's token force-cancels");
    }
}
