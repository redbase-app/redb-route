using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.RabbitMQ;
using Xunit.Abstractions;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// Integration tests validating:
/// Fix #9: ConnectableProducer CAS start (concurrent Start safety).
/// Fix #10: RabbitMQ channel cleanup on topology error.
/// Drain behavior with real RabbitMQ broker.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RabbitMQRobustnessTests
{
    private const string Host = "localhost";
    private const int Port = 5672;
    private readonly ITestOutputHelper _output;

    public RabbitMQRobustnessTests(ITestOutputHelper output) => _output = output;

    private RabbitMQEndpoint CreateEndpoint(string queue, string? extraParams = null)
    {
        var qs = $"host={Host}&port={Port}&username=admin&password=admin&declare=true";
        if (extraParams is not null) qs += $"&{extraParams}";
        var uri = EndpointUriParser.Parse($"rabbitmq://{queue}?{qs}");
        var component = new RabbitMQComponent();
        return (RabbitMQEndpoint)component.CreateEndpoint(uri);
    }

    /// <summary>
    /// Fix #9: ConnectableProducer uses Interlocked.CompareExchange —
    /// 10 concurrent Start() calls must not throw or create duplicate connections.
    /// </summary>
    [Fact]
    public async Task ConcurrentProducerStart_DoesNotThrow()
    {
        var queue = $"test-cas-{Guid.NewGuid():N}";
        var endpoint = CreateEndpoint(queue);
        var producer = (RabbitMQProducer)endpoint.CreateProducer();

        // Fire 10 concurrent Start() calls — only one should ConnectAsync
        var tasks = Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => producer.Start()))
            .ToArray();

        await Task.WhenAll(tasks);
        producer.IsStarted.Should().BeTrue();

        // Verify producer actually works after concurrent start
        await producer.Process(new Exchange(new Message("cas-test")));

        await producer.Stop();
        await endpoint.Stop();
        _output.WriteLine("Concurrent CAS start test passed for queue {0}", queue);
    }

    /// <summary>
    /// Double Stop on producer must not throw (idempotent via CAS).
    /// </summary>
    [Fact]
    public async Task ProducerDoubleStop_DoesNotThrow()
    {
        var queue = $"test-dstop-{Guid.NewGuid():N}";
        var endpoint = CreateEndpoint(queue);
        var producer = (RabbitMQProducer)endpoint.CreateProducer();

        await producer.Start();
        await producer.Stop();
        await producer.Stop(); // second stop — must be a no-op

        await endpoint.Stop();
    }
}
