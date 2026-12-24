using System.Net.WebSockets;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.WebSocket;

namespace redb.Route.Tests.WebSocket;

/// <summary>
/// Server-side sends: one send at a time per socket for pushes and replies together, a client that does not read is
/// dropped after sendTimeout, and a broadcast goes on to the other clients.
/// </summary>
public sealed class WsSendTests : IAsyncLifetime
{
    private readonly int _port = global::redb.Route.Tests.Shared.TestPorts.Next();
    private WsConsumer? _consumer;
    private readonly List<ClientWebSocket> _clients = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var client in _clients) client.Dispose();
        if (_consumer is not null) await _consumer.Stop();
    }

    private async Task<WsConsumer> StartServer(Dictionary<string, string> parameters)
    {
        var component = new WsComponent();
        var endpoint = (WsEndpoint)component.CreateEndpoint(
            new EndpointUri("ws", $"/127.0.0.1:{_port}/ws", $"ws:127.0.0.1:{_port}/ws", parameters));
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var exchange = ci.Arg<IExchange>();
                exchange.Out = new Message($"reply:{exchange.In.Body}");
                return Task.CompletedTask;
            });
        _consumer = new WsConsumer(endpoint, processor, endpoint.EndpointOptions);
        await _consumer.Start();
        return _consumer;
    }

    private async Task<ClientWebSocket> Connect()
    {
        var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/ws"), CancellationToken.None);
        _clients.Add(client);
        await TestWait.Until(() => _consumer!.ActiveConnections == _clients.Count);
        return client;
    }

    /// <summary>Reads messages until <paramref name="count"/> came; returns them.</summary>
    private static async Task<List<byte[]>> ReadMessages(ClientWebSocket client, int count, TimeSpan within)
    {
        using var cts = new CancellationTokenSource(within);
        var messages = new List<byte[]>();
        var buffer = new byte[64 * 1024];
        while (messages.Count < count)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await client.ReceiveAsync(buffer, cts.Token);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);
            messages.Add(ms.ToArray());
        }
        return messages;
    }

    [Fact]
    public void SendTimeout_defaults_to_30_seconds_and_refuses_a_negative_value()
    {
        new WsEndpointOptions().SendTimeout.Should().Be(30_000);

        var act = () => new WsEndpointOptions { SendTimeout = -1 }.Validate();
        act.Should().Throw<ArgumentException>().WithMessage("*sendTimeout*");
    }

    [Fact]
    public async Task Pushes_and_replies_to_one_client_at_the_same_time_all_arrive()
    {
        var consumer = await StartServer(new Dictionary<string, string> { ["inOut"] = "true" });
        var client = await Connect();
        var reading = ReadMessages(client, 300, TimeSpan.FromSeconds(30));

        var pushes = Enumerable.Range(0, 200).Select(i =>
            Task.Run(() => consumer.SendToClients(BitConverter.GetBytes(i), WebSocketMessageType.Binary, null, CancellationToken.None)));
        var requests = Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++)
                await client.SendAsync(System.Text.Encoding.UTF8.GetBytes($"q{i}"), WebSocketMessageType.Text, true, CancellationToken.None);
        });

        var sent = await Task.WhenAll(pushes);
        await requests;
        var messages = await reading;

        sent.Should().AllSatisfy(n => n.Should().Be(1));
        messages.Should().HaveCount(300);
    }

    [Fact]
    public async Task A_client_that_does_not_read_is_dropped_and_the_others_get_every_push()
    {
        var consumer = await StartServer(new Dictionary<string, string> { ["sendTimeout"] = "3000" });
        var reader = await Connect();
        var stalled = await Connect();
        var reading = ReadMessages(reader, 20, TimeSpan.FromSeconds(60));

        var payload = new byte[1024 * 1024];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            await consumer.SendToClients(payload, WebSocketMessageType.Binary, null, CancellationToken.None);
        watch.Stop();

        (await reading).Should().HaveCount(20);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "one slow client holds the broadcast for sendTimeout at most");
        await TestWait.Until(() => consumer.ActiveConnections == 1);
        consumer.ConnectionIds.Should().HaveCount(1);
        stalled.State.Should().NotBe(WebSocketState.Connecting);
    }
}
