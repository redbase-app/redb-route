using System.Text;
using MQTTnet;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.MqttNet;
using redb.Route.MqttNet.Connection;

namespace redb.Route.Tests.MqttNet;

/// <summary>
/// How the consumer settles a message after the route (Camel paho-mqtt5 as corrected by CAMEL-25793): a success is
/// acknowledged; a failure is acknowledged when the broker would never send it again (QoS 0, or a session not kept after
/// disconnect) and otherwise left unacknowledged while the consumer reconnects after a backoff. Serial and concurrent
/// mode follow the same rule.
/// </summary>
public sealed class MqttConsumerSettleTests
{
    private sealed class Harness
    {
        public required IMqttClient Client { get; init; }
        public required IConsumer Consumer { get; init; }
        public int Acks;

        /// <summary>The broker takes an acknowledgement when this ends.</summary>
        public Task AckTaken = Task.CompletedTask;

        public MqttApplicationMessageReceivedEventArgs Args(MqttQualityOfServiceLevel qos, string payload = "m")
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic("test/topic")
                .WithPayload(Encoding.UTF8.GetBytes(payload))
                .WithQualityOfServiceLevel(qos)
                .Build();
            return new MqttApplicationMessageReceivedEventArgs("c1", message,
                new MqttPublishPacket { Topic = "test/topic", QualityOfServiceLevel = qos },
                (_, _) => { Interlocked.Increment(ref Acks); return AckTaken; });
        }

        public Task Receive(MqttApplicationMessageReceivedEventArgs args)
        {
            Client.ApplicationMessageReceivedAsync += Raise.Event<Func<MqttApplicationMessageReceivedEventArgs, Task>>(args);
            return Task.CompletedTask;
        }

        public MqttConsumer Mqtt => (MqttConsumer)Consumer;
    }

    private static async Task<Harness> StartAsync(IProcessor processor, bool keptSession, int concurrentConsumers = 1)
    {
        var parameters = new Dictionary<string, string>
        {
            ["mode"] = "Subscribe",
            ["broker"] = "main",
            ["qos"] = "1",
            ["concurrentConsumers"] = concurrentConsumers.ToString(),
        };
        var component = new MqttComponent();
        var endpoint = (MqttEndpoint)component.CreateEndpoint(
            new EndpointUri("mqtt", "test/topic", "mqtt:test/topic", parameters));

        var client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(true);
        // The consumer reads "kept" from the client's own options: MQTTnet speaks MQTT 5 by default.
        client.Options.Returns(keptSession
            ? new MqttClientOptionsBuilder().WithTcpServer("localhost").WithCleanSession(false)
                .WithSessionExpiryInterval(300).Build()
            : new MqttClientOptionsBuilder().WithTcpServer("localhost").WithCleanSession(true).Build());
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new MqttClientConnectResult { IsSessionPresent = true }));

        var factory = Substitute.For<IMqttClientFactory>();
        factory.ReturnsClient(client);
        var registry = Substitute.For<IMqttBrokerRegistry>();
        registry.GetOptions("main").Returns(new MqttBrokerOptions { Server = "localhost" });
        registry.Contains("main").Returns(true);
        endpoint.MqttComponent.ClientFactory = factory;
        endpoint.MqttComponent.BrokerRegistry = registry;

        var consumer = endpoint.CreateConsumer(processor);
        await consumer.Start();
        return new Harness { Client = client, Consumer = consumer };
    }

    private static IProcessor Succeeding() => Substitute.For<IProcessor>();

    private static IProcessor Failing()
    {
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("route failed")));
        return processor;
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Success_IsAcknowledged_AfterTheRoute(int concurrentConsumers)
    {
        var h = await StartAsync(Succeeding(), keptSession: true, concurrentConsumers);
        var args = h.Args(MqttQualityOfServiceLevel.AtLeastOnce);
        await h.Receive(args);
        await WaitUntil(() => Volatile.Read(ref h.Acks) == 1);
        await h.Consumer.Stop();

        args.AutoAcknowledge.Should().BeFalse("the consumer acknowledges after the route, not MQTTnet on receipt");
        h.Acks.Should().Be(1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Failure_SessionNotKept_IsAcknowledged_WithoutReconnect(int concurrentConsumers)
    {
        var h = await StartAsync(Failing(), keptSession: false, concurrentConsumers);
        await h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce));
        await WaitUntil(() => Volatile.Read(ref h.Acks) == 1);
        await Task.Delay(1500);
        await h.Consumer.Stop();

        h.Acks.Should().Be(1, "the broker would never send it again: holding the ack only fills the receive window");
        await h.Client.DidNotReceive().ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failure_QoS0_OnAKeptSession_IsAcknowledged_WithoutReconnect()
    {
        var h = await StartAsync(Failing(), keptSession: true);
        await h.Receive(h.Args(MqttQualityOfServiceLevel.AtMostOnce));
        await WaitUntil(() => Volatile.Read(ref h.Acks) == 1);
        await Task.Delay(1500);
        await h.Consumer.Stop();

        h.Acks.Should().Be(1);
        await h.Client.DidNotReceive().ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(MqttQualityOfServiceLevel.AtLeastOnce, 1)]
    [InlineData(MqttQualityOfServiceLevel.ExactlyOnce, 1)]
    [InlineData(MqttQualityOfServiceLevel.AtLeastOnce, 4)]
    public async Task Failure_KeptSession_IsNotAcknowledged_AndTheConsumerReconnects(
        MqttQualityOfServiceLevel qos, int concurrentConsumers)
    {
        var h = await StartAsync(Failing(), keptSession: true, concurrentConsumers);
        await h.Receive(h.Args(qos));
        await WaitUntil(() => h.Client.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMqttClient.ConnectAsync)));
        await h.Consumer.Stop();

        h.Acks.Should().Be(0, "the broker sends it again only when the client connects again to the kept session");
        await h.Client.Received(1).ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
        h.Mqtt.FailedReconnects.Should().Be(1);
    }

    [Fact]
    public async Task RollbackOnly_KeptSession_IsAFailure()
    {
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask)
            .AndDoes(call => call.Arg<IExchange>().MarkRollbackOnly());
        var h = await StartAsync(processor, keptSession: true);
        await h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce));
        await WaitUntil(() => h.Mqtt.FailedReconnects == 1);
        await h.Consumer.Stop();

        h.Acks.Should().Be(0);
        h.Mqtt.FailedReconnects.Should().Be(1);
    }

    [Fact]
    public async Task Failure_DuringStop_StartsNoReconnect()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await gate.Task;
                throw new InvalidOperationException("route failed while the consumer stops");
            });
        var h = await StartAsync(processor, keptSession: true);
        var receiving = Task.Run(() => h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce)));
        await Task.Delay(100);

        var stopping = h.Consumer.Stop();
        await Task.Delay(100);
        gate.SetResult();
        await stopping;
        await receiving;
        await Task.Delay(1500);

        h.Acks.Should().Be(0, "a failure while stopping is left unacknowledged");
        h.Mqtt.FailedReconnects.Should().Be(0, "a failure while stopping starts no reconnect");
        await h.Client.DidNotReceive().ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Success_AfterAReconnect_ResetsTheBackoff()
    {
        var calls = 0;
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref calls) == 1
                ? Task.FromException(new InvalidOperationException("first delivery fails"))
                : Task.CompletedTask);
        var h = await StartAsync(processor, keptSession: true);

        await h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce));
        await WaitUntil(() => h.Client.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IMqttClient.ConnectAsync)));
        h.Mqtt.FailedReconnects.Should().Be(1);

        // The broker sends it again on the new connection.
        await h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce));
        await WaitUntil(() => Volatile.Read(ref h.Acks) == 1);
        await h.Consumer.Stop();

        h.Acks.Should().Be(1);
        h.Mqtt.FailedReconnects.Should().Be(0, "a success resets the backoff");
    }

    /// <summary>
    /// The route has ended, the broker has not taken the acknowledgement yet: a stop waits for it before it disconnects.
    /// A connection closed under it makes the broker send a processed message again.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public async Task AStop_WaitsForTheAcknowledgement_BeforeItDisconnects(int concurrentConsumers, bool routeFails)
    {
        // A failed message is acknowledged when the session is not kept.
        var h = await StartAsync(routeFails ? Failing() : Succeeding(), keptSession: !routeFails, concurrentConsumers);
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.AckTaken = taken.Task;

        // On a thread of its own: the substitute hands the message over and waits for the handler, which waits for the ack.
        var receiving = Task.Run(() => h.Receive(h.Args(MqttQualityOfServiceLevel.AtLeastOnce)));
        await WaitUntil(() => Volatile.Read(ref h.Acks) == 1);

        var stop = h.Consumer.Stop();
        await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(1)));
        var disconnectedUnderIt = Disconnects(h.Client) > 0;
        var stoppedUnderIt = stop.IsCompleted;

        taken.SetResult();
        await receiving.WaitAsync(TimeSpan.FromSeconds(10));
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        disconnectedUnderIt.Should().BeFalse("the broker had not taken the acknowledgement yet");
        stoppedUnderIt.Should().BeFalse("a message is in work until it is settled");
        Disconnects(h.Client).Should().Be(1, "the stop goes on once the message is settled");
        h.Acks.Should().Be(1);
    }

    private static int Disconnects(IMqttClient client)
        => client.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IMqttClient.DisconnectAsync));

    [Theory]
    [InlineData(1, 128_000, 1_000)]
    [InlineData(2, 128_000, 2_000)]
    [InlineData(8, 128_000, 128_000)]
    [InlineData(9, 128_000, 128_000)]
    [InlineData(40, 128_000, 128_000)]
    [InlineData(10, 5_000, 5_000)]
    [InlineData(3, 0, 1_000)]
    public void ReconnectDelay_DoublesFromOneSecond_UpToTheMaximum(int attempt, int max, int expectedMs)
        => MqttConsumer.ReconnectDelay(attempt, max).TotalMilliseconds.Should().Be(expectedMs);
}
