using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using RabbitMQ.Client;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.RabbitMQ;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// A stop that comes while a message is being settled: the route has ended, the broker has not taken the settle yet. The
/// stop waits for it before it closes the channel; a channel closed under it gives a processed message back to the queue.
/// Runs on a substituted connection: the settle is held open, which no broker does on demand.
/// </summary>
public sealed class RabbitMQStopSettleTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_connections")]
    private static extern ref ConcurrentDictionary<string, Lazy<Task<IConnection>>> PoolOf(RabbitMQComponent component);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AStop_WaitsForTheSettle_BeforeItClosesTheChannel(bool transacted, bool routeFails)
    {
        var settling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Held()
        {
            settling.TrySetResult();
            return release.Task;
        }

        IAsyncBasicConsumer? subscribed = null;
        var channel = Substitute.For<IChannel>();
        channel.IsOpen.Returns(true);
        channel.BasicConsumeAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<IDictionary<string, object?>?>(), Arg.Any<IAsyncBasicConsumer>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                subscribed = call.Arg<IAsyncBasicConsumer>();
                return Task.FromResult("tag");
            });
        if (transacted)
        {
            // The settle takes effect at the commit: that is what is held.
            channel.TxCommitAsync(Arg.Any<CancellationToken>()).Returns(_ => Held());
        }
        else
        {
            channel.BasicAckAsync(Arg.Any<ulong>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ValueTask(Held()));
            channel.BasicRejectAsync(Arg.Any<ulong>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ValueTask(Held()));
        }

        var connection = Substitute.For<IConnection>();
        connection.IsOpen.Returns(true);
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(channel));

        var component = new RabbitMQComponent();
        var endpoint = (RabbitMQEndpoint)component.CreateEndpoint(EndpointUriParser.Parse(
            "rabbitmq://orders?host=localhost&declare=false&maximumRetryAttempts=1&retryDelay=0"
            + (transacted ? "&transacted=true" : "")));
        PoolOf(component)[RabbitMQComponent.ResolveConnectionKey(endpoint.EndpointOptions)] =
            new Lazy<Task<IConnection>>(() => Task.FromResult(connection));

        var route = Substitute.For<IProcessor>();
        if (routeFails)
            route.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new InvalidOperationException("route failed")));
        var consumer = (RabbitMQConsumer)endpoint.CreateConsumer(route);
        await consumer.Start();

        var delivery = subscribed!.HandleBasicDeliverAsync("tag", 1, false, "", "orders", new BasicProperties(),
            Encoding.UTF8.GetBytes("m"));
        await settling.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stop = consumer.Stop();
        await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(1)));
        var closedUnderTheSettle = Closes(channel) > 0;
        var stoppedUnderTheSettle = stop.IsCompleted;

        release.SetResult();
        await delivery.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        closedUnderTheSettle.Should().BeFalse("the broker had not taken the settle yet");
        stoppedUnderTheSettle.Should().BeFalse("a message is in work until it is settled");
        Closes(channel).Should().Be(1, "the stop goes on once the message is settled");
        consumer.ProcessedCount.Should().Be(routeFails ? 0 : 1);
    }

    private static int Closes(IChannel channel)
        => channel.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IChannel.CloseAsync));
}
