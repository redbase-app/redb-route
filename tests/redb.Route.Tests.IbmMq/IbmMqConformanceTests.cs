using redb.Route.Abstractions;
using redb.Route.IbmMq;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.IbmMq;

/// <summary>
/// The IBM MQ connector against <see cref="ConnectorConformance{TStand}"/>, in poll receive mode. The queues of a queue
/// manager are fixed objects: every case reads <c>DEV.QUEUE.CONFORMANCE</c> of <c>tests/docker/ibmmq/redb-tests.mqsc</c>,
/// emptied before and after it, and its backout queue <c>DEV.QUEUE.CONFORMANCE.BOQ</c> is the dead letter queue.
/// <para>
/// How the cases map onto IBM MQ: attempts are the broker's own redelivery, <c>transacted=true</c> with
/// <c>backoutThreshold</c> set to the attempts (a message runs on backout counts 0 to attempts-1, then goes to the
/// backout queue); acknowledgement on receipt is the default consumer, whose MQGET takes the message outside a unit of
/// work; a batch always reads under syncpoint, so it takes only the threshold. <c>backoutDelay=0</c> keeps the
/// redelivery quick. Runs in the IBM MQ collection, which runs alone: the restart case breaks the queue manager for
/// every connection of the suite. Expects IBM MQ at localhost:1414.
/// </para>
/// </summary>
[Trait("Category", "Integration")]
[Collection("IbmMqIntegration")]
public sealed class IbmMqConformanceTests : ConnectorConformance<IbmMqStand>
{
    private const string Queue = "DEV.QUEUE.CONFORMANCE";
    private const string BackoutQueue = "DEV.QUEUE.CONFORMANCE.BOQ";
    private const string Login = "channel=DEV.APP.SVRCONN&queueManager=QM1&user=app&password=admin";

    protected override IbmMqStand Stand => IbmMqStand.Instance;

    protected override ConnectorTraits Traits { get; } = new()
    {
        AckOnReceipt = true, Transactions = true, DeadLetter = true, Concurrency = true, Batch = true,
    };

    protected override int BrokerPort => 1414;

    protected override IComponent CreateComponent() => new IbmMqComponent();

    protected override async Task<ConformanceQueue> CreateQueueAsync(bool deadLetter)
    {
        await EmptyAsync();
        return new ConformanceQueue(Queue, deadLetter ? BackoutQueue : null);
    }

    protected override Task DeleteQueueAsync(ConformanceQueue queue) => EmptyAsync();

    protected override string ConsumerUri(ConformanceQueue queue, ConsumerSettings settings)
    {
        // A batch starts only with a backout or dead letter queue to divert to, so the backout queue is always named;
        // with no threshold it is not used outside a batch.
        var uri = $"wmq:{queue.Name}?host=localhost&port={settings.Port ?? BrokerPort}&{Login}"
            + $"&waitInterval=500&backoutDelay=0&backoutQueue={BackoutQueue}";
        if (settings.Attempts is { } attempts && !settings.AckOnReceipt)
            uri += (settings.BatchSize is null ? "&transacted=true" : "") + $"&backoutThreshold={attempts}";
        if (settings.Concurrency is { } concurrency)
            uri += $"&concurrentConsumers={concurrency}";
        if (settings.BatchSize is { } size)
            uri += $"&batching=true&maxBatchMessages={size}&pollTimeoutMs={(int)settings.BatchWait.TotalMilliseconds}";
        return uri;
    }

    // Left unset the producer follows a block too; that rule is IbmMqIntegrationTests' own.
    protected override string ProducerUri(ConformanceQueue queue, bool transacted)
        => $"wmq:{queue.Name}?host=localhost&port={BrokerPort}&{Login}" + (transacted ? "&transacted=true" : "");

    private async Task EmptyAsync()
    {
        await Stand.DrainAsync(Queue, TimeSpan.Zero);
        await Stand.DrainAsync(BackoutQueue, TimeSpan.Zero);
    }
}
