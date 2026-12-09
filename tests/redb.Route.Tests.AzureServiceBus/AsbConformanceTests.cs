using redb.Route.Abstractions;
using redb.Route.AzureServiceBus;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// The Service Bus connector against <see cref="ConnectorConformance{TStand}"/>, on <see cref="AsbFaultStand"/>. The
/// emulator creates no entity on request, so the queues are fixed in <c>tests/docker/servicebus/Config.json</c> and a test
/// takes one emptied: <c>queue.conformance</c>, or <c>queue.conformance.2</c> for a test that asks for two attempts. The
/// attempts are the entity's <c>MaxDeliveryCount</c> (3 and 2): a failed message is abandoned and the entity delivers it
/// again, then moves it to its dead letter queue. Not applicable here, and passing without running: the start while the
/// broker is down (the processor opens no connection when it starts: the route is Started at once and the client
/// connects by itself once the emulator is up). Runs alone: the restart case breaks the emulator for every connection of
/// the suite; every case needs the stand, so the class runs only in a fault run
/// (<c>run-fault-suite.sh --broker servicebus</c>).
/// </summary>
[Trait("Category", "Integration")]
[Collection(AsbEmulatorRestartCollection.Name)]
public sealed class AsbConformanceTests : ConnectorConformance<AsbFaultStand>
{
    private const string Queue = "queue.conformance";
    private const string TwoAttemptsQueue = "queue.conformance.2";

    protected override AsbFaultStand Stand => AsbFaultStand.Instance;

    protected override ConnectorTraits Traits { get; } = new()
    {
        AckOnReceipt = true, Transactions = true, DeadLetter = true, Concurrency = true, Batch = true, LateBroker = false,
    };

    protected override int BrokerPort => 5672;

    protected override IComponent CreateComponent() => new AzureServiceBusComponent();

    protected override Task<ConformanceQueue> CreateQueueAsync(bool deadLetter) => TakeAsync(Queue);

    protected override Task<ConformanceQueue> CreateQueueAsync(bool deadLetter, int attempts) => attempts switch
    {
        3 => TakeAsync(Queue),
        2 => TakeAsync(TwoAttemptsQueue),
        _ => throw new NotSupportedException($"No queue of the stand delivers a message {attempts} times."),
    };

    protected override async Task DeleteQueueAsync(ConformanceQueue queue)
    {
        await Stand.DrainAsync(queue.Name, TimeSpan.FromMilliseconds(500));
        await Stand.DrainAsync(queue.DeadLetter!, TimeSpan.FromMilliseconds(500));
    }

    protected override string ConsumerUri(ConformanceQueue queue, ConsumerSettings settings)
    {
        var uri = $"asb://{queue.Name}?connectionString={AsbFaultStand.ConnectionString}";
        if (settings.AckOnReceipt)
            uri += "&ackMode=auto";
        if (settings.Concurrency is { } concurrency)
            uri += $"&maxConcurrentCalls={concurrency}";
        if (settings.BatchSize is { } size)
            uri += $"&batching=true&maxBatchMessages={size}&pollTimeoutMs={(int)settings.BatchWait.TotalMilliseconds}";
        return uri;
    }

    protected override string ProducerUri(ConformanceQueue queue, bool transacted)
        => $"asb://{queue.Name}?connectionString={AsbFaultStand.ConnectionString}" + (transacted ? "&transacted=true" : "");

    private async Task<ConformanceQueue> TakeAsync(string name)
    {
        var queue = new ConformanceQueue(name, $"{name}/$deadletterqueue");
        await DeleteQueueAsync(queue);
        return queue;
    }
}
