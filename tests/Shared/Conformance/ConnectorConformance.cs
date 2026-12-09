using System.Collections.Concurrent;
using System.Text;
using redb.Route.Abstractions;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.Processors;
using redb.Route.Transactions;

namespace redb.Route.Tests.Conformance;

/// <summary>
/// What a queue connector must do, as tests a connector's suite inherits: the class gives the endpoints and the stand,
/// the tests check the connector against the broker read and written through the broker's own client
/// (<see cref="IConnectorStand"/>). This part holds the lifecycle and the acknowledgement: a start while the broker is
/// down, a broker restart, a stop with a message in work, a retry, a poison message, receipt acknowledgement and a
/// rolled back send. A case the connector does not have (<see cref="ConnectorTraits"/>) passes without running; the
/// trait list of the suite says which ones those are.
/// <para>
/// The restart case breaks the broker's container: it runs only in a fault run (<see cref="BrokerFaultFactAttribute"/>),
/// so a suite that inherits this class puts it in a collection that runs alone.
/// </para>
/// </summary>
/// <typeparam name="TStand">The connector's stand.</typeparam>
public abstract partial class ConnectorConformance<TStand> where TStand : IConnectorStand
{
    /// <summary>How long a test waits for the broker or the route.</summary>
    protected TimeSpan Wait => Stand.Wait;

    /// <summary>The broker the suite runs against.</summary>
    protected abstract TStand Stand { get; }

    /// <summary>What the connector has; the cases it lacks pass without running.</summary>
    protected abstract ConnectorTraits Traits { get; }

    /// <summary>The port the broker takes connections on, for the case of a start while the broker is down.</summary>
    protected abstract int BrokerPort { get; }

    /// <summary>A new component of the connector, added to each test's context.</summary>
    protected abstract IComponent CreateComponent();

    /// <summary>
    /// Makes an empty queue for one test, with a dead letter queue when <paramref name="deadLetter"/> is set; the queue
    /// takes messages put by <see cref="IConnectorStand.PutAsync"/> before a consumer starts.
    /// </summary>
    protected abstract Task<ConformanceQueue> CreateQueueAsync(bool deadLetter);

    /// <summary>
    /// The queue of a test that asks for <paramref name="attempts"/> attempts per message. Where the broker counts the
    /// attempts on the queue itself (the delivery count of a Service Bus entity), the queue is chosen by them; by default
    /// the connector counts them and this is <see cref="CreateQueueAsync(bool)"/>.
    /// </summary>
    protected virtual Task<ConformanceQueue> CreateQueueAsync(bool deadLetter, int attempts) => CreateQueueAsync(deadLetter);

    /// <summary>Removes what <see cref="CreateQueueAsync"/> made, or empties it where the queues are fixed.</summary>
    protected abstract Task DeleteQueueAsync(ConformanceQueue queue);

    /// <summary>The consumer endpoint on <paramref name="queue"/> with <paramref name="settings"/>.</summary>
    protected abstract string ConsumerUri(ConformanceQueue queue, ConsumerSettings settings);

    /// <summary>
    /// The producer endpoint that sends to <paramref name="queue"/>; <paramref name="transacted"/> joins a transacted block.
    /// </summary>
    protected abstract string ProducerUri(ConformanceQueue queue, bool transacted);

    /// <summary>
    /// Whether <paramref name="queue"/> takes messages again after a broker restart; a broker that keeps nothing over a
    /// restart has it only once the consumer declared it anew. Default: <c>true</c>.
    /// </summary>
    protected virtual Task<bool> QueueIsBackAsync(ConformanceQueue queue) => Task.FromResult(true);

    /// <summary>The text of a received message: UTF-8 bytes or a string.</summary>
    protected virtual string Text(IMessage message) => message.Body switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        null => "",
        var body => body.ToString() ?? "",
    };

    [Fact]
    public async Task A_consumer_started_while_the_broker_is_down_receives_once_it_is_up()
    {
        if (!Traits.LateBroker)
            return;
        var queue = await CreateQueueAsync(deadLetter: false);
        try
        {
            await using var broker = new LateBroker("localhost", BrokerPort);
            var received = new ConcurrentQueue<string>();
            await using var context = NewContext(new RouteEngineOptions
            {
                ShutdownTimeout = TimeSpan.FromSeconds(5),
                ConsumerStartRetry = new ConsumerStartRetryOptions
                {
                    Delay = TimeSpan.FromMilliseconds(200), Multiplier = 1.0, MaxDelay = TimeSpan.FromMilliseconds(200),
                },
            });
            context.AddRoutes(r => r.From(ConsumerUri(queue, new ConsumerSettings { Port = broker.Port })).RouteId("late")
                .Process(e => received.Enqueue(Text(e.In))));

            await context.Start();
            context.GetRoute("late")!.Status.Should().Be(RouteStatus.Errored, "nothing takes connections on the port yet");

            broker.Open();
            (await Until(() => context.GetRoute("late")!.Status == RouteStatus.Started)).Should()
                .BeTrue("the consumer start retry starts the consumer once the broker is up");

            await Stand.PutAsync(queue.Name, "after the broker came up");
            (await Until(() => received.Contains("after the broker came up"))).Should().BeTrue();
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [BrokerFaultFact]
    public async Task A_consumer_reads_the_queue_again_after_the_broker_restarts()
    {
        var fault = Stand.Fault ?? throw new InvalidOperationException(
            "A fault run without the broker's container: the stand's container variable is not set.");
        var queue = await CreateQueueAsync(deadLetter: false);
        try
        {
            var received = new ConcurrentQueue<string>();
            await using var context = NewContext();
            var uri = ConsumerUri(queue, new ConsumerSettings());
            context.AddRoutes(r => r.From(uri).RouteId("restarted").Process(e => received.Enqueue(Text(e.In))));
            await context.Start();

            await Stand.PutAsync(queue.Name, "before");
            (await Until(() => received.Contains("before"))).Should().BeTrue("the route reads the queue before the restart");

            await fault.RestartAsync();
            var statistics = (IEndpointStatistics)context.GetEndpoint(uri);
            (await Until(() => statistics.Reconnects > 0)).Should().BeTrue("the connection supervisor counts the reconnect");

            // The broker may take the first put after a restart only once its listener and the queue are back.
            (await BrokerFault.UntilAsync(() => QueueIsBackAsync(queue), Wait, TimeSpan.FromMilliseconds(500))).Should()
                .BeTrue("the queue is back with the subscription");
            (await BrokerFault.UntilAsync(async () =>
            {
                try { await Stand.PutAsync(queue.Name, "after"); return true; }
                catch (Exception) { return false; }
            }, Wait, TimeSpan.FromMilliseconds(500))).Should().BeTrue("the broker takes a message once it is back");

            (await Until(() => received.Contains("after"))).Should().BeTrue("the consumer reads what was put after the restart");
            statistics.Reconnects.Should().Be(1, "one restart is one reconnect");
            statistics.HealthStatus.Should().Be(EndpointHealthStatus.Healthy, "the connection is back");
            context.GetRoute("restarted")!.Status.Should().Be(RouteStatus.Started, "a lost connection does not stop the route");
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [Fact]
    public async Task A_stop_waits_for_the_message_in_work_and_nothing_goes_back_to_the_queue()
    {
        var queue = await CreateQueueAsync(deadLetter: false);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = 0;
            var context = NewContext();
            context.AddRoutes(r => r.From(ConsumerUri(queue, new ConsumerSettings())).Process(async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(500, ct);
                Interlocked.Increment(ref finished);
            }));
            await context.Start();

            await Stand.PutAsync(queue.Name, "in work");
            await started.Task.WaitAsync(Wait);
            await context.Stop();
            await context.DisposeAsync();

            Volatile.Read(ref finished).Should().Be(1, "the stop waits for the message in work");
            (await Stand.DrainAsync(queue.Name, TimeSpan.FromSeconds(1))).Should().BeEmpty(
                "the message finished before the stop is acknowledged");
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [Fact]
    public async Task A_failed_message_is_tried_again_and_acknowledged_once_it_succeeds()
    {
        var queue = await CreateQueueAsync(deadLetter: Traits.DeadLetter, attempts: 3);
        try
        {
            var attempts = 0;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (var context = NewContext())
            {
                context.AddRoutes(r => r.From(ConsumerUri(queue, new ConsumerSettings { Attempts = 3 })).Process(_ =>
                {
                    if (Interlocked.Increment(ref attempts) < 3)
                        throw new InvalidOperationException("this attempt fails");
                    done.TrySetResult();
                }));
                await context.Start();
                await Stand.PutAsync(queue.Name, "flaky");
                await done.Task.WaitAsync(Wait);
                await Task.Delay(500);
            }

            Volatile.Read(ref attempts).Should().Be(3, "two failed attempts, then the one that succeeds");
            (await Stand.DrainAsync(queue.Name, TimeSpan.FromSeconds(1))).Should().BeEmpty("the success is acknowledged");
            if (queue.DeadLetter is { } deadLetter)
                (await Stand.DrainAsync(deadLetter, TimeSpan.FromSeconds(1))).Should().BeEmpty("it never failed for good");
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [Fact]
    public async Task A_poison_message_lands_in_the_dead_letter_queue_after_its_attempts()
    {
        if (!Traits.DeadLetter)
            return;
        var queue = await CreateQueueAsync(deadLetter: true, attempts: 3);
        try
        {
            var attempts = 0;
            IReadOnlyList<string> deadLettered;
            await using (var context = NewContext())
            {
                context.AddRoutes(r => r.From(ConsumerUri(queue, new ConsumerSettings { Attempts = 3 })).Process(_ =>
                {
                    Interlocked.Increment(ref attempts);
                    throw new InvalidOperationException("always fails");
                }));
                await context.Start();
                await Stand.PutAsync(queue.Name, "poison");
                deadLettered = await Stand.DrainAsync(queue.DeadLetter!, Wait);
                await Task.Delay(500);
            }

            deadLettered.Should().Equal("poison");
            Volatile.Read(ref attempts).Should().Be(3, "three attempts and no more: a poison message must not loop");
            (await Stand.DrainAsync(queue.Name, TimeSpan.FromSeconds(1))).Should().BeEmpty();
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [Fact]
    public async Task With_acknowledgement_on_receipt_a_failed_message_is_not_tried_again()
    {
        if (!Traits.AckOnReceipt)
            return;
        var queue = await CreateQueueAsync(deadLetter: false);
        try
        {
            var attempts = 0;
            await using (var context = NewContext())
            {
                // One attempt in the consumer: what is checked is that the broker does not deliver the message again.
                var settings = new ConsumerSettings { AckOnReceipt = true, Attempts = 1 };
                context.AddRoutes(r => r.From(ConsumerUri(queue, settings)).Process(_ =>
                {
                    Interlocked.Increment(ref attempts);
                    throw new InvalidOperationException("fails");
                }));
                await context.Start();
                await Stand.PutAsync(queue.Name, "at most once");
                (await Until(() => Volatile.Read(ref attempts) > 0)).Should().BeTrue();
                await Task.Delay(2000);
            }

            Volatile.Read(ref attempts).Should().Be(1,
                "the broker settled the message when it handed it over and does not deliver it again");
            (await Stand.DrainAsync(queue.Name, TimeSpan.FromSeconds(1))).Should().BeEmpty();
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    [Fact]
    public async Task A_send_in_a_rolled_back_block_sends_nothing_and_one_in_a_committed_block_arrives()
    {
        if (!Traits.Transactions)
            return;
        var queue = await CreateQueueAsync(deadLetter: false);
        try
        {
            await using var context = NewContext();
            await context.Start();
            var producer = context.GetEndpoint(ProducerUri(queue, transacted: true)).CreateProducer();
            await producer.Start();
            try
            {
                var failed = () => InTransaction(new Exchange(new Message("rolled back")), async (e, ct) =>
                {
                    await producer.Process(e, ct);
                    throw new InvalidOperationException("the unit of work failed");
                });
                await failed.Should().ThrowAsync<InvalidOperationException>();
                await InTransaction(new Exchange(new Message("committed")), (e, ct) => producer.Process(e, ct));
            }
            finally
            {
                await producer.Stop();
            }

            (await Stand.DrainAsync(queue.Name, Wait)).Should().Equal(["committed"],
                "the rolled back send never reaches the queue, the committed one does");
        }
        finally
        {
            await DeleteQueueAsync(queue);
        }
    }

    /// <summary>A context with the connector's component.</summary>
    protected RouteContext NewContext(RouteEngineOptions? options = null)
    {
        var context = options is null ? new RouteContext() : new RouteContext(options: options);
        context.AddComponent(CreateComponent());
        return context;
    }

    /// <summary>Runs <paramref name="body"/> as a <c>.Transacted()</c> block does: the sends commit or roll back with it.</summary>
    protected static Task InTransaction(IExchange exchange, Func<IExchange, CancellationToken, Task> body)
        => new TransactedProcessor(new DelegateProcessor(body), new TransactionPolicy()).Process(exchange);

    /// <summary>Waits up to <see cref="Wait"/> for <paramref name="condition"/>.</summary>
    protected async Task<bool> Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                return false;
            await Task.Delay(50);
        }
        return true;
    }
}

/// <summary>What a connector has, for <see cref="ConnectorConformance{TStand}"/>: a case it lacks passes without running.</summary>
public sealed record ConnectorTraits
{
    /// <summary>The broker can settle a message on hand-off (at most once): RabbitMQ <c>ackMode=auto</c>.</summary>
    public bool AckOnReceipt { get; init; }

    /// <summary>A producer joins a transacted block: its sends commit or roll back with it.</summary>
    public bool Transactions { get; init; }

    /// <summary>A message that fails all its attempts goes to a dead letter queue.</summary>
    public bool DeadLetter { get; init; }

    /// <summary>The consumer runs more than one message at a time when asked (<see cref="ConsumerSettings.Concurrency"/>).</summary>
    public bool Concurrency { get; init; }

    /// <summary>The consumer hands the route a batch of messages (<see cref="ConsumerSettings.BatchSize"/>).</summary>
    public bool Batch { get; init; }

    /// <summary>
    /// A consumer started while nothing takes connections fails its start and comes up through the consumer start retry
    /// once the broker is there (<see cref="LateBroker"/>, a port opened late). <c>false</c> where that does not apply:
    /// the client opens no connection at start, or it is sent past the late port to the address the broker announces.
    /// </summary>
    public bool LateBroker { get; init; } = true;
}

/// <summary>A queue of one conformance test: its name and its dead letter queue, if it has one.</summary>
public sealed record ConformanceQueue(string Name, string? DeadLetter);

/// <summary>How a conformance test wants its consumer.</summary>
public sealed record ConsumerSettings
{
    /// <summary>Attempts per message, the first included; <c>null</c>: the connector's default.</summary>
    public int? Attempts { get; init; }

    /// <summary>The broker settles the message on hand-off.</summary>
    public bool AckOnReceipt { get; init; }

    /// <summary>The port to connect to instead of the broker's (a <see cref="LateBroker"/>); <c>null</c>: the broker's.</summary>
    public int? Port { get; init; }

    /// <summary>How many messages run at once; <c>null</c>: the connector's default.</summary>
    public int? Concurrency { get; init; }

    /// <summary>
    /// Batch mode: up to this many messages per exchange, the body a list of <see cref="IMessage"/>; <c>null</c>: one
    /// message per exchange.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>In batch mode, how long the consumer waits for more messages before it runs a batch that is not full.</summary>
    public TimeSpan BatchWait { get; init; } = TimeSpan.FromSeconds(2);
}
