using redb.Route.Abstractions;
using redb.Route.AzureServiceBus;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// The Service Bus session consumer (<c>enableSessions=true</c>) against <see cref="ConnectorConformance{TStand}"/>, on
/// <see cref="AsbFaultStand"/>. Every message the stand and the producer put carries the session
/// <see cref="AsbFaultStand.Session"/>. The queues are fixed in <c>tests/docker/servicebus/Config.json</c>:
/// <c>queue.conformance.session</c>, or <c>queue.conformance.session.2</c> for a test that asks for two attempts (the
/// entity's <c>MaxDeliveryCount</c>). Not applicable here, and passing without running: the start while the broker is down
/// (as for <see cref="AsbConformanceTests"/>), concurrency (the messages of one session run one after the other) and
/// batches (a session entity is not read in batches). Runs alone and only in a fault run
/// (<c>run-fault-suite.sh --broker servicebus</c>).
/// </summary>
[Trait("Category", "Integration")]
[Collection(AsbEmulatorRestartCollection.Name)]
public sealed class AsbSessionConformanceTests : ConnectorConformance<AsbFaultStand>
{
    private const string Queue = "queue.conformance.session";
    private const string TwoAttemptsQueue = "queue.conformance.session.2";

    protected override AsbFaultStand Stand => AsbFaultStand.Instance;

    protected override ConnectorTraits Traits { get; } = new()
    {
        AckOnReceipt = true, Transactions = true, DeadLetter = true, Concurrency = false, Batch = false, LateBroker = false,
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
        var uri = $"asb://{queue.Name}?connectionString={AsbFaultStand.ConnectionString}&enableSessions=true";
        if (settings.AckOnReceipt)
            uri += "&ackMode=auto";
        return uri;
    }

    protected override string ProducerUri(ConformanceQueue queue, bool transacted)
        => $"asb://{queue.Name}?connectionString={AsbFaultStand.ConnectionString}&producerSessionId={AsbFaultStand.Session}"
           + (transacted ? "&transacted=true" : "");

    private async Task<ConformanceQueue> TakeAsync(string name)
    {
        var queue = new ConformanceQueue(name, $"{name}/$deadletterqueue");
        await DeleteQueueAsync(queue);
        return queue;
    }
}
