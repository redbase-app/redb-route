using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using NSubstitute;
using redb.Route.Abstractions;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.Definitions;
using redb.Route.Extensions;
using redb.Route.Processors;

namespace redb.Route.Tests.Core;

/// <summary>
/// A consumer that fails to start with its context (a broker not up yet) is started again in the background
/// (<see cref="RouteEngineOptions.ConsumerStartRetry"/>): the route stays Errored while it waits and becomes Started
/// once the consumer starts. The start-up log names the Errored routes instead of reporting everything operational.
/// </summary>
public sealed class ConsumerStartRetryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose() { }

        private sealed class Logger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries)
                    owner.Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class Recorder : IRouteLifecycleListener
    {
        public List<string> Events { get; } = [];

        public Task OnRouteStarted(string routeId, CancellationToken ct)
        {
            lock (Events) Events.Add($"RouteStarted:{routeId}");
            return Task.CompletedTask;
        }

        public Task OnRouteErrored(string routeId, Exception ex, CancellationToken ct)
        {
            lock (Events) Events.Add($"RouteErrored:{routeId}");
            return Task.CompletedTask;
        }
    }

    /// <summary>A consumer whose first <paramref name="failures"/> starts throw, then starts succeed.</summary>
    private static IConsumer Consumer(int failures)
    {
        var calls = 0;
        var consumer = Substitute.For<IConsumer>();
        consumer.Start(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            return Interlocked.Increment(ref calls) <= failures
                ? Task.FromException(new InvalidOperationException("broker unreachable"))
                : Task.CompletedTask;
        });
        consumer.Stop(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        return consumer;
    }

    private static RouteContext Context(ConsumerStartRetryOptions retry, ILoggerFactory? loggerFactory = null) =>
        new(loggerFactory: loggerFactory, options: new RouteEngineOptions
        {
            ShutdownTimeout = TimeSpan.FromMilliseconds(500),
            ConsumerStartRetry = retry,
        });

    private static ConsumerStartRetryOptions Fast(int maxAttempts = 0, bool enabled = true) => new()
    {
        Enabled = enabled,
        Delay = TimeSpan.FromMilliseconds(20),
        Multiplier = 1.0,
        MaxDelay = TimeSpan.FromMilliseconds(20),
        MaxAttempts = maxAttempts,
    };

    private static void AddRoute(RouteContext context, string id, IConsumer consumer, bool autoStart = true)
    {
        context.AddConsumer(consumer);
        context.AddRoute(new CompiledRoute(id, $"direct://{id}", new RouteDefinition(),
            new PipelineProcessor(), consumer, Substitute.For<IEndpoint>()) { AutoStart = autoStart });
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("the condition did not come true in time");
            await Task.Delay(10);
        }
    }

    private static int StartCalls(IConsumer consumer) =>
        consumer.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IConsumer.Start));

    [Fact]
    public async Task A_consumer_that_failed_to_start_is_started_again_and_the_route_becomes_Started()
    {
        await using var context = Context(Fast());
        var recorder = new Recorder();
        context.AddLifecycleListener(recorder);
        var consumer = Consumer(failures: 3);
        AddRoute(context, "late-broker", consumer);

        await context.Start();
        context.GetRoute("late-broker")!.Status.Should().Be(RouteStatus.Errored);

        await Until(() => context.GetRoute("late-broker")!.Status == RouteStatus.Started);

        StartCalls(consumer).Should().Be(4, "one start with the context and three retries, the last one succeeding");
        lock (recorder.Events)
            recorder.Events.Should().Equal("RouteErrored:late-broker", "RouteStarted:late-broker");
    }

    [Fact]
    public async Task The_retries_stop_after_MaxAttempts_and_the_route_stays_Errored()
    {
        await using var context = Context(Fast(maxAttempts: 2));
        var consumer = Consumer(failures: int.MaxValue);
        AddRoute(context, "never-up", consumer);

        await context.Start();
        await Until(() => StartCalls(consumer) == 3);
        await Task.Delay(200);

        StartCalls(consumer).Should().Be(3, "one start with the context and two retries");
        context.GetRoute("never-up")!.Status.Should().Be(RouteStatus.Errored);
    }

    [Fact]
    public async Task With_retry_off_the_consumer_is_not_started_again()
    {
        await using var context = Context(Fast(enabled: false));
        var consumer = Consumer(failures: 1);
        AddRoute(context, "no-retry", consumer);

        await context.Start();
        await Task.Delay(200);

        StartCalls(consumer).Should().Be(1);
        context.GetRoute("no-retry")!.Status.Should().Be(RouteStatus.Errored);
    }

    [Fact]
    public async Task Stopping_the_context_ends_the_retries()
    {
        var context = Context(Fast());
        var consumer = Consumer(failures: int.MaxValue);
        AddRoute(context, "stopped-context", consumer);

        await context.Start();
        await Until(() => StartCalls(consumer) >= 2);
        await context.Stop();
        var afterStop = StartCalls(consumer);
        await Task.Delay(200);

        StartCalls(consumer).Should().Be(afterStop);
        await context.DisposeAsync();
    }

    [Fact]
    public async Task A_route_stopped_by_hand_is_not_started_again()
    {
        var retry = Fast();
        retry.Delay = retry.MaxDelay = TimeSpan.FromMilliseconds(300);
        await using var context = Context(retry);
        var consumer = Consumer(failures: 1);
        AddRoute(context, "by-hand", consumer);

        await context.Start();
        await context.StopRoute("by-hand");
        await Task.Delay(600);

        StartCalls(consumer).Should().Be(1);
        context.GetRoute("by-hand")!.Status.Should().Be(RouteStatus.Stopped);
    }

    [Fact]
    public async Task A_route_failed_by_the_control_bus_is_not_started_again()
    {
        // controlbus action=fail stops the route and marks it Errored: an Errored the retry did not leave behind.
        var retry = Fast();
        retry.Delay = retry.MaxDelay = TimeSpan.FromMilliseconds(300);
        await using var context = Context(retry);
        var consumer = Consumer(failures: 1);
        AddRoute(context, "failed-by-hand", consumer);

        await context.Start();
        await context.StopRoute("failed-by-hand");
        context.GetRoute("failed-by-hand")!.Status = RouteStatus.Errored;
        await Task.Delay(600);

        StartCalls(consumer).Should().Be(1);
        context.GetRoute("failed-by-hand")!.Status.Should().Be(RouteStatus.Errored);
    }

    [Fact]
    public async Task A_route_started_by_hand_meanwhile_is_left_to_it()
    {
        var retry = Fast();
        retry.Delay = retry.MaxDelay = TimeSpan.FromMilliseconds(300);
        await using var context = Context(retry);
        var consumer = Consumer(failures: 1);
        AddRoute(context, "started-by-hand", consumer);

        await context.Start();
        await context.StartRoute("started-by-hand");
        await Task.Delay(600);

        StartCalls(consumer).Should().Be(2, "the start with the context and the start by hand, no retry");
        context.GetRoute("started-by-hand")!.Status.Should().Be(RouteStatus.Started);
    }

    private sealed class RefusingPolicy : IRoutePolicy
    {
        public int Starts;

        public Task OnStart(IRouteContext context, CompiledRoute route, CancellationToken ct)
        {
            Interlocked.Increment(ref Starts);
            throw new InvalidOperationException("policy refuses");
        }
    }

    [Fact]
    public async Task A_policy_that_refuses_on_retry_leaves_no_consumer_running()
    {
        await using var context = Context(Fast());
        var consumer = Consumer(failures: 1);
        AddRoute(context, "refused", consumer);
        var policy = new RefusingPolicy();
        context.GetRoute("refused")!.Policy = policy;

        await context.Start();
        await Until(() => Volatile.Read(ref policy.Starts) == 1);
        await Task.Delay(200);

        StartCalls(consumer).Should().Be(1, "the policy is asked before the consumer, as StartRoute does");
        context.GetRoute("refused")!.Status.Should().Be(RouteStatus.Errored);
        policy.Starts.Should().Be(1, "a refusing policy ends the retry");
    }

    [Fact]
    public async Task A_route_with_AutoStart_off_is_not_retried()
    {
        await using var context = Context(Fast());
        var consumer = Consumer(failures: int.MaxValue);
        AddRoute(context, "manual", consumer, autoStart: false);

        await context.Start();
        await Task.Delay(200);

        StartCalls(consumer).Should().Be(0);
        context.GetRoute("manual")!.Status.Should().Be(RouteStatus.Stopped);
    }

    [Fact]
    public async Task The_start_log_names_the_Errored_routes_instead_of_all_endpoints_operational()
    {
        var provider = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        var retry = Fast();
        retry.Delay = retry.MaxDelay = TimeSpan.FromSeconds(30);
        await using var context = Context(retry, factory);
        AddRoute(context, "good", Consumer(failures: 0));
        AddRoute(context, "bad", Consumer(failures: int.MaxValue));

        await context.Start();

        List<(LogLevel Level, string Text)> entries;
        lock (provider.Entries) entries = [.. provider.Entries];
        entries.Should().NotContain(e => e.Text.Contains("endpoints operational"));
        entries.Should().Contain(e => e.Level == LogLevel.Warning
                                      && e.Text.Contains("1 of 2 route(s) Errored: bad")
                                      && e.Text.Contains("started again in the background"));
    }

    [Fact]
    public async Task The_start_log_reports_all_operational_when_every_route_started()
    {
        var provider = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        await using var context = Context(Fast(), factory);
        AddRoute(context, "good", Consumer(failures: 0));

        await context.Start();

        lock (provider.Entries)
            provider.Entries.Should().Contain(e => e.Level == LogLevel.Information
                                                   && e.Text.Contains("endpoints operational"));
    }

    [Theory]
    [InlineData(0, 2.0, 60_000, 0)]
    [InlineData(2_000, 0.5, 60_000, 0)]
    [InlineData(2_000, 2.0, 1_000, 0)]
    [InlineData(2_000, 2.0, 60_000, -1)]
    public void Invalid_settings_are_refused_when_the_context_is_created(
        int delayMs, double multiplier, int maxDelayMs, int maxAttempts)
    {
        var retry = new ConsumerStartRetryOptions
        {
            Delay = TimeSpan.FromMilliseconds(delayMs),
            Multiplier = multiplier,
            MaxDelay = TimeSpan.FromMilliseconds(maxDelayMs),
            MaxAttempts = maxAttempts,
        };

        var act = () => Context(retry);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void The_defaults_retry_without_a_limit_from_two_seconds_up_to_a_minute()
    {
        var retry = new RouteEngineOptions().ConsumerStartRetry;

        retry.Enabled.Should().BeTrue();
        retry.Delay.Should().Be(TimeSpan.FromSeconds(2));
        retry.Multiplier.Should().Be(2.0);
        retry.MaxDelay.Should().Be(TimeSpan.FromMinutes(1));
        retry.MaxAttempts.Should().Be(0);
        retry.UnhealthyOnRestarting.Should().BeTrue("Camel 4.7 and later report a restarting route DOWN");
        retry.UnhealthyOnExhausted.Should().BeTrue("Camel 4.7 and later report an exhausted route DOWN");
    }

    private static async Task<HealthStatus> Health(RouteContext context) =>
        (await new RouteHealthCheck(context).CheckHealthAsync(new HealthCheckContext())).Status;

    [Theory]
    [InlineData(true, HealthStatus.Unhealthy)]
    [InlineData(false, HealthStatus.Degraded)]
    public async Task UnhealthyOnRestarting_decides_the_health_of_a_route_that_waits_for_a_retry(
        bool unhealthyOnRestarting, HealthStatus expected)
    {
        // A long first pause: the route waits for its first retry while the check is read.
        var retry = Fast();
        retry.Delay = retry.MaxDelay = TimeSpan.FromMinutes(1);
        retry.UnhealthyOnRestarting = unhealthyOnRestarting;
        retry.UnhealthyOnExhausted = !unhealthyOnRestarting;
        await using var context = Context(retry);
        AddRoute(context, "waiting", Consumer(failures: 1));

        await context.Start();

        context.GetRoute("waiting")!.Status.Should().Be(RouteStatus.Errored);
        context.IsErroredRouteUnhealthy(context.GetRoute("waiting")!).Should().Be(unhealthyOnRestarting);
        (await Health(context)).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, HealthStatus.Unhealthy)]
    [InlineData(false, HealthStatus.Degraded)]
    public async Task UnhealthyOnExhausted_decides_the_health_of_a_route_whose_retries_ran_out(
        bool unhealthyOnExhausted, HealthStatus expected)
    {
        var retry = Fast(maxAttempts: 1);
        retry.UnhealthyOnExhausted = unhealthyOnExhausted;
        retry.UnhealthyOnRestarting = !unhealthyOnExhausted;
        await using var context = Context(retry);
        var consumer = Consumer(failures: int.MaxValue);
        AddRoute(context, "never-up", consumer);

        await context.Start();
        await Until(() => StartCalls(consumer) == 2);
        await Until(() => context.IsErroredRouteUnhealthy(context.GetRoute("never-up")!) == unhealthyOnExhausted);

        context.GetRoute("never-up")!.Status.Should().Be(RouteStatus.Errored);
        (await Health(context)).Should().Be(expected);
    }
}
