using MQTTnet;
using NSubstitute;
using redb.Route.MqttNet.Connection;

namespace redb.Route.Tests.MqttNet;

/// <summary>Sets a substitute <see cref="IMqttClientFactory"/> up to hand out one client.</summary>
internal static class MqttClientFactoryMocks
{
    /// <summary>
    /// Both factory methods return <paramref name="client"/>; the one with a message handler attaches it to the client,
    /// as a real factory does, so a test raises the client's message event at the consumer.
    /// </summary>
    public static void ReturnsClient(this IMqttClientFactory factory, IMqttClient client)
    {
        factory.CreateConnectedClientAsync(Arg.Any<MqttBrokerOptions>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(client));
        factory.CreateConnectedClientAsync(Arg.Any<MqttBrokerOptions>(), Arg.Any<string?>(),
                Arg.Any<Func<MqttApplicationMessageReceivedEventArgs, Task>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                client.ApplicationMessageReceivedAsync += call.ArgAt<Func<MqttApplicationMessageReceivedEventArgs, Task>>(2);
                return Task.FromResult(client);
            });
    }
}
