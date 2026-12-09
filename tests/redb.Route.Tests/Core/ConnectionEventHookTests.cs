using System.Collections.Concurrent;
using AwesomeAssertions;
using redb.Route.Abstractions;
using redb.Route.ControlBus;
using redb.Route.Core;

namespace redb.Route.Tests.Core;

/// <summary>
/// The connection event hook: what a <see cref="ConnectionSupervisor"/> reports reaches
/// <see cref="IRouteLifecycleListener.OnConnectionEvent"/> and the <c>controlbus:notify</c> routes, in order, with the
/// endpoint and the consumer's route; a failing or slow listener holds up nothing; and a route can react with the
/// existing <c>controlbus:route</c> actions.
/// </summary>
public sealed class ConnectionEventHookTests
{
    [Fact]
    public async Task A_listener_gets_loss_failed_attempt_and_recovery_in_order_with_endpoint_and_route()
    {
        await using var context = new RouteContext();
        var listener = new RecordingListener();
        context.AddLifecycleListener(listener);
        var endpoint = await StartSource(context);

        var worker = endpoint.Worker!;
        worker.Lost(new IOException("connect to amqp://user:s3cret@host broken"));
        worker.Failed(new IOException("refused"));
        worker.Restored();

        (await Eventually(() => listener.Events.Count == 3)).Should().BeTrue();
        var events = listener.Events.ToArray();
        events.Select(e => e.Kind).Should().Equal(
            ConnectionEventKind.Lost, ConnectionEventKind.AttemptFailed, ConnectionEventKind.Restored);
        events.Should().AllSatisfy(e =>
        {
            e.RouteId.Should().Be("orders-in", "the route whose consumer reads from the endpoint");
            e.Endpoint.Should().StartWith("sup:");
            e.Connection.Should().Be("sup worker");
        });
        events[0].ErrorMessage.Should().NotContain("s3cret");
        events[1].Attempt.Should().Be(1);
        events[1].State.Should().Be(ConnectionState.Disconnected);
        events[2].Reconnects.Should().Be(1);
    }

    [Fact]
    public async Task The_event_reader_ends_when_the_context_is_disposed()
    {
        var context = new RouteContext();
        var listener = new RecordingListener();
        context.AddLifecycleListener(listener);
        var endpoint = await StartSource(context);
        endpoint.Worker!.Lost(new IOException("broken"));
        (await Eventually(() => listener.Events.Count == 1)).Should().BeTrue();
        var reader = context.ConnectionEventReader;
        reader.Should().NotBeNull();

        await context.DisposeAsync();

        (await Task.WhenAny(reader!, Task.Delay(TimeSpan.FromSeconds(5)))).Should().BeSameAs(reader,
            "nothing of the dispatcher runs after the context is gone");
    }

    [Fact]
    public async Task A_producer_connection_has_no_route()
    {
        await using var context = new RouteContext();
        var listener = new RecordingListener();
        context.AddLifecycleListener(listener);
        context.AddComponent(new SupervisedComponent());
        var endpoint = (SupervisedEndpoint)context.GetEndpoint("sup://producer-side");

        endpoint.Supervise("sup producer", null).Lost(new IOException("broken"));

        (await Eventually(() => listener.Events.Count == 1)).Should().BeTrue();
        listener.Events.Single().RouteId.Should().BeNull();
    }

    [Fact]
    public async Task A_throwing_or_blocked_listener_holds_up_nothing_and_full_queues_drop_the_oldest()
    {
        await using var context = new RouteContext();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var throwing = new RecordingListener { Throw = true };
        var blocked = new RecordingListener { Gate = gate.Task };
        context.AddLifecycleListener(throwing);
        context.AddLifecycleListener(blocked);
        var endpoint = await StartSource(context);
        var worker = endpoint.Worker!;

        var reports = Task.Run(() =>
        {
            for (var i = 0; i < 1500; i++)
            {
                worker.Lost(new IOException("broken"));
                worker.Restored();
            }
        });
        (await Task.WhenAny(reports, Task.Delay(TimeSpan.FromSeconds(10)))).Should().BeSameAs(reports,
            "the supervisor never waits for listeners");
        context.DroppedConnectionEvents.Should().BeGreaterThan(0, "3000 events do not fit the queue of a blocked listener");

        gate.SetResult();
        (await Eventually(() => blocked.Events.Count >= ConnectionEventDispatcher.Capacity)).Should().BeTrue();
        throwing.Calls.Should().BeGreaterThan(0, "the throwing listener was called and its errors only logged");
    }

    [Fact]
    public async Task A_notify_route_gets_the_connection_events_as_messages()
    {
        var received = new ConcurrentQueue<IMessage>();
        await using var context = new RouteContext();
        context.AddComponent(new SupervisedComponent());
        context.AddRoutes(r =>
        {
            r.From("sup://broker").RouteId("orders-in").Process(_ => { });
            r.From("controlbus:notify?events=ConnectionLost,ConnectionRestored").RouteId("watch")
                .Process(e => received.Enqueue(e.In));
        });
        await context.Start();
        var worker = ((SupervisedEndpoint)context.GetEndpoint("sup://broker")).Worker!;

        worker.Lost(new IOException("broken"));
        worker.Failed(new IOException("refused"));
        worker.Restored();

        (await Eventually(() => received.Count == 2)).Should().BeTrue("ReconnectFailed is filtered out");
        var lost = received.Single(m => m.GetHeader<string>(ControlBusHeaders.Event) == "ConnectionLost");
        lost.GetHeader<string>(ControlBusHeaders.RouteId).Should().Be("orders-in");
        lost.GetHeader<string>(ControlBusHeaders.Connection).Should().Be("sup worker");
        lost.GetHeader<string>(ControlBusHeaders.ConnectionState).Should().Be("Recovering");
        lost.GetHeader<string>(ControlBusHeaders.Error).Should().Be("broken");
        received.Should().ContainSingle(m => m.GetHeader<string>(ControlBusHeaders.Event) == "ConnectionRestored");
    }

    [Fact]
    public async Task A_route_fails_the_consumer_route_on_a_failed_reconnect_with_controlbus_route()
    {
        await using var context = new RouteContext();
        context.AddComponent(new SupervisedComponent());
        context.AddRoutes(r =>
        {
            r.From("sup://broker").RouteId("orders-in").Process(_ => { });
            r.From("controlbus:notify?events=ReconnectFailed&routeId=orders-in").RouteId("give-up")
                .To("controlbus:route?routeId=orders-in&action=fail");
        });
        await context.Start();
        var worker = ((SupervisedEndpoint)context.GetEndpoint("sup://broker")).Worker!;

        worker.Lost(new IOException("broken"));
        worker.Failed(new IOException("refused"));

        (await Eventually(() => context.Routes.Single(x => x.RouteId == "orders-in").Status == RouteStatus.Errored))
            .Should().BeTrue("the reaction route failed the consumer route");
    }

    private static async Task<SupervisedEndpoint> StartSource(RouteContext context)
    {
        context.AddComponent(new SupervisedComponent());
        context.AddRoutes(r => r.From("sup://broker").RouteId("orders-in").Process(_ => { }));
        await context.Start();
        return (SupervisedEndpoint)context.GetEndpoint("sup://broker");
    }

    private static async Task<bool> Eventually(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }
        return condition();
    }

    private sealed class RecordingListener : IRouteLifecycleListener
    {
        public ConcurrentQueue<ConnectionEvent> Events { get; } = new();
        public bool Throw { get; init; }
        public Task? Gate { get; init; }
        public int Calls;

        public async Task OnConnectionEvent(ConnectionEvent connectionEvent, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (Gate is { } gate)
                await gate;
            if (Throw)
                throw new InvalidOperationException("listener bug");
            Events.Enqueue(connectionEvent);
        }
    }

    private sealed class SupervisedComponent : ComponentBase
    {
        public override string Scheme => "sup";
        public override IEndpoint CreateEndpoint(EndpointUri uri) => new SupervisedEndpoint(uri, this);
    }

    private sealed class SupervisedOptions : EndpointOptions
    {
        public override void Validate() { }
    }

    private sealed class SupervisedEndpoint(EndpointUri uri, IComponent component)
        : EndpointBase<SupervisedOptions>(uri, component, new SupervisedOptions())
    {
        public ConnectionSupervisor? Worker { get; set; }

        public override IProducer CreateProducer() => throw new NotSupportedException();
        public override IConsumer CreateConsumer(IProcessor processor) => new SupervisedConsumer(this);
    }

    /// <summary>A consumer that supervises one connection while it runs, as a broker consumer does.</summary>
    private sealed class SupervisedConsumer(SupervisedEndpoint endpoint) : IConsumer
    {
        public IEndpoint Endpoint => endpoint;

        public Task Start(CancellationToken ct = default)
        {
            endpoint.Worker = endpoint.Supervise("sup worker", null);
            return Task.CompletedTask;
        }

        public Task Stop(CancellationToken ct = default)
        {
            if (endpoint.Worker is { } worker)
                endpoint.Unsupervise(worker);
            return Task.CompletedTask;
        }
    }
}
