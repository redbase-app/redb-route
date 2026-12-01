using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Extensions;
using redb.Route.Processors;
using redb.Route.RabbitMQ;
using redb.Route.Transactions;
using Xunit.Abstractions;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// A broker that blocks its publishers (a memory or disk alarm): a publish must fail within its confirm timeout instead
/// of waiting for a confirm that does not come.
/// <para>
/// Expects the <c>rabbitmq</c> profile of <c>docker-compose.tests.yml</c> (localhost:5672 and management on 15672,
/// admin/admin) and the <c>docker</c> CLI on the machine that runs the tests: the alarm is raised with
/// <c>rabbitmqctl set_vm_memory_high_watermark 0</c> in the container <c>route-rabbitmq</c> (or the one named by
/// <c>REDB_RABBITMQ_CONTAINER</c>). The alarm blocks every publisher of the broker, so the class runs alone.
/// </para>
/// </summary>
[Trait("Category", "Integration")]
[Collection(BlockedBrokerCollection.Name)]
public sealed class RabbitMQBlockedBrokerTests
{
    private const string Host = "localhost";
    private const int Port = 5672;
    private const string DefaultWatermark = "0.6";
    private readonly ITestOutputHelper _output;

    public RabbitMQBlockedBrokerTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task APublish_ToABlockedBroker_FailsWithinTheDefaultConfirmTimeout()
    {
        var queue = $"test-blocked-{Guid.NewGuid():N}";
        var endpoint = CreateEndpoint(queue);
        var producer = endpoint.CreateProducer();
        await producer.Start();
        try
        {
            // The connection is open and a publish is confirmed before the broker blocks.
            await producer.Process(new Exchange(new Message("before")));

            await RaiseMemoryAlarm();
            try
            {
                var watch = Stopwatch.StartNew();
                var send = producer.Process(new Exchange(new Message("while blocked")));
                var finished = await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(20)));
                watch.Stop();
                _output.WriteLine($"publish ended after {watch.Elapsed.TotalSeconds:F1}s, completed={finished == send}");

                finished.Should().BeSameAs(send, "the confirm timeout bounds a publish to a blocked broker");
                var act = async () => await send;
                var thrown = (await act.Should().ThrowAsync<RabbitMQPublishTimeoutException>()).Which;
                thrown.Timeout.Should().Be(TimeSpan.FromSeconds(5));
                thrown.Should().BeAssignableTo<TimeoutException>("a handler for TimeoutException takes it too");
                watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the default confirm timeout is 5 seconds");
            }
            finally
            {
                await ClearMemoryAlarm();
            }

            // The producer works again once the broker resumes.
            await producer.Process(new Exchange(new Message("after")));
        }
        finally
        {
            await producer.Stop();
            await endpoint.Stop();
        }
    }

    [Fact]
    public async Task ATimedOutSend_ReachesTheRoutesOnExceptionForItsType()
    {
        var queue = $"test-blocked-route-{Guid.NewGuid():N}";
        var taken = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var context = new RouteContext();
        context.AddComponent(new RabbitMQComponent());
        context.AddRoutes(r => r
            .From("direct://send-to-blocked")
            .OnException<RabbitMQPublishTimeoutException>().Handled().Process(e => taken.TrySetResult(e.Exception!)).End()
            .OnException<Exception>().Handled().Process(e => taken.TrySetResult(new InvalidOperationException("the catch-all took it", e.Exception))).End()
            .To($"rabbitmq://{queue}?host={Host}&port={Port}&username=admin&password=admin&declare=true&confirmTimeout=1500"));
        await context.Start();

        var producer = context.GetEndpoint("direct://send-to-blocked").CreateProducer();
        await producer.Start();
        await producer.Process(new Exchange(new Message("before")));

        await RaiseMemoryAlarm();
        try
        {
            var watch = Stopwatch.StartNew();
            await producer.Process(new Exchange(new Message("while blocked")));
            watch.Stop();

            var exception = await taken.Task.WaitAsync(TimeSpan.FromSeconds(10));
            exception.Should().BeOfType<RabbitMQPublishTimeoutException>()
                .Which.Timeout.Should().Be(TimeSpan.FromMilliseconds(1500));
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(6), "confirmTimeout=1500 bounds the send");
        }
        finally
        {
            await ClearMemoryAlarm();
        }
    }

    [Fact]
    public async Task ATransactedBlocksCommit_ToABlockedBroker_FailsWithinTheConfirmTimeout()
    {
        var queue = $"test-blocked-tx-{Guid.NewGuid():N}";
        var endpoint = CreateEndpoint(queue, "transacted=true&confirmTimeout=1500");
        var producer = endpoint.CreateProducer();
        await producer.Start();
        try
        {
            // The transacted channel is open and one block is committed before the broker blocks.
            await InTransaction(new Exchange(new Message("before")), (e, ct) => producer.Process(e, ct));

            await RaiseMemoryAlarm();
            try
            {
                var watch = Stopwatch.StartNew();
                var commit = InTransaction(new Exchange(new Message("while blocked")), (e, ct) => producer.Process(e, ct));
                var finished = await Task.WhenAny(commit, Task.Delay(TimeSpan.FromSeconds(20)));
                watch.Stop();
                _output.WriteLine($"commit ended after {watch.Elapsed.TotalSeconds:F1}s, completed={finished == commit}");

                finished.Should().BeSameAs(commit, "the confirm timeout bounds the tx.commit as it bounds a confirm");
                var act = async () => await commit;
                await act.Should().ThrowAsync<RabbitMQPublishTimeoutException>();
                watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(6));
            }
            finally
            {
                await ClearMemoryAlarm();
            }

            // A new block commits on a fresh channel once the broker resumes.
            await InTransaction(new Exchange(new Message("after")), (e, ct) => producer.Process(e, ct));
        }
        finally
        {
            await producer.Stop();
            await endpoint.Stop();
        }
    }

    [Fact]
    public async Task ASendSideEndpoint_IsCriticalWhileTheBrokerBlocksIt_AndRecoversByItself()
    {
        var queue = $"test-blocked-health-{Guid.NewGuid():N}";
        var uri = $"rabbitmq://{queue}?host={Host}&port={Port}&username=admin&password=admin&declare=true&confirmTimeout=1500";
        await using var context = new RouteContext();
        context.AddComponent(new RabbitMQComponent());
        context.AddRoutes(r => r
            .From("direct://send-and-watch")
            .OnException<RabbitMQPublishTimeoutException>().Handled().End()
            .To(uri));
        await context.Start();
        var producer = context.GetEndpoint("direct://send-and-watch").CreateProducer();
        await producer.Start();
        await producer.Process(new Exchange(new Message("before")));

        var endpoint = (IEndpointStatistics)context.GetEndpoint(uri);
        var health = new RouteHealthCheck(context);
        endpoint.HealthStatus.Should().Be(EndpointHealthStatus.Healthy);
        (await health.CheckHealthAsync(new HealthCheckContext())).Status.Should().Be(HealthStatus.Healthy);

        await RaiseMemoryAlarm();
        try
        {
            // The broker blocks a connection once it publishes: this send is the one it blocks on.
            await producer.Process(new Exchange(new Message("while blocked")));
            await WaitFor(() => endpoint.HealthStatus == EndpointHealthStatus.Critical, "the endpoint turns Critical");
            endpoint.HealthReason.Should().Contain("blocks publishing").And.Contain("memory", "the broker's own reason is shown");

            var blocked = await health.CheckHealthAsync(new HealthCheckContext());
            _output.WriteLine(System.Text.Json.JsonSerializer.Serialize(blocked.Data));
            blocked.Status.Should().Be(HealthStatus.Degraded, "a blocked broker never makes the context Unhealthy");
            System.Text.Json.JsonSerializer.Serialize(blocked.Data).Should().Contain(queue).And.NotContain("password=admin");
        }
        finally
        {
            await ClearMemoryAlarm();
        }

        await WaitFor(() => endpoint.HealthStatus != EndpointHealthStatus.Critical, "the endpoint recovers when the broker unblocks");
        endpoint.HealthReason.Should().NotContain("blocks publishing");
        (await health.CheckHealthAsync(new HealthCheckContext())).Status.Should().Be(HealthStatus.Healthy);
    }

    private static async Task WaitFor(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, because);
            await Task.Delay(100);
        }
    }

    /// <summary>Runs <paramref name="body"/> inside a transacted block, as <c>.Transacted()</c> on a route does.</summary>
    private static Task InTransaction(IExchange exchange, Func<IExchange, CancellationToken, Task> body) =>
        new TransactedProcessor(new DelegateProcessor(body), new TransactionPolicy()).Process(exchange);

    private static RabbitMQEndpoint CreateEndpoint(string queue, string? extraParams = null)
    {
        var qs = $"host={Host}&port={Port}&username=admin&password=admin&declare=true";
        if (extraParams is not null) qs += $"&{extraParams}";
        var uri = EndpointUriParser.Parse($"rabbitmq://{queue}?{qs}");
        return (RabbitMQEndpoint)new RabbitMQComponent().CreateEndpoint(uri);
    }

    private async Task RaiseMemoryAlarm()
    {
        await Rabbitmqctl("set_vm_memory_high_watermark 0");
        await WaitForMemoryAlarm(true);
    }

    private async Task ClearMemoryAlarm()
    {
        await Rabbitmqctl($"set_vm_memory_high_watermark {DefaultWatermark}");
        await WaitForMemoryAlarm(false);
    }

    private async Task Rabbitmqctl(string arguments)
    {
        var container = Environment.GetEnvironmentVariable("REDB_RABBITMQ_CONTAINER") is { Length: > 0 } name
            ? name
            : "route-rabbitmq";
        var start = new ProcessStartInfo("docker", $"exec {container} rabbitmqctl {arguments}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        _output.WriteLine($"rabbitmqctl {arguments}: exit {process.ExitCode} {output.Trim()} {error.Trim()}");
        process.ExitCode.Should().Be(0, $"rabbitmqctl {arguments} must succeed: {error}");
    }

    /// <summary>Waits until the management API reports the node's memory alarm raised or cleared.</summary>
    private static async Task WaitForMemoryAlarm(bool raised)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://{Host}:15672/") };
        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes("admin:admin")));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            using var nodes = JsonDocument.Parse(await http.GetStringAsync("api/nodes"));
            if (nodes.RootElement.EnumerateArray().All(n => n.GetProperty("mem_alarm").GetBoolean() == raised))
                return;
            await Task.Delay(250);
        }
        throw new TimeoutException($"The broker's memory alarm did not become {(raised ? "raised" : "cleared")} in 30 s.");
    }
}

/// <summary>The blocked-broker tests stop every publisher of the broker, so nothing runs beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BlockedBrokerCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "RabbitMQ blocked broker";
}
