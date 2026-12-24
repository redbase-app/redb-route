using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.Http;
using redb.Route.WebSocket;

namespace redb.Route.Tests.WebSocket;

/// <summary>
/// A stop that fails part-way still gives the port back: a route whose callback on the processing token throws when
/// the stop cancels it fails the consumer's stop, and the listener must not outlive it. It runs apart from the suite:
/// beside it, WsProducerReconnectTests at times sent right after its own server stopped without failing.
/// </summary>
[Collection(nameof(WsStopFailureTests))]
public sealed class WsStopFailureTests : IAsyncLifetime
{
    private readonly SharedHttpServerManager _manager = new();
    private readonly RouteContext _ctx = new(options: new RouteEngineOptions { ShutdownTimeout = TimeSpan.FromMilliseconds(300) });

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _manager.DisposeAsync();
    }

    [Fact]
    public async Task The_port_is_free_after_a_stop_that_failed_part_way()
    {
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackThrew = 0;
        _ctx.AddComponent(new WsComponent { ServerManager = _manager });
        _ctx.AddRoutes(r => r.From($"ws://127.0.0.1:{port}/slow").Process(async (_, ct) =>
        {
            ct.Register(() =>
            {
                Interlocked.Exchange(ref callbackThrew, 1);
                throw new InvalidOperationException("a callback of the route fails on cancel");
            });
            entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
        }));
        await _ctx.Start();

        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/slow"), CancellationToken.None);
        await client.SendAsync(Encoding.UTF8.GetBytes("hold"), WebSocketMessageType.Text, true, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await _ctx.Stop();

        Volatile.Read(ref callbackThrew).Should().Be(1, "the stop cancelled the exchange in flight");
        using var probe = new TcpClient();
        await FluentActions.Awaiting(() => probe.ConnectAsync("127.0.0.1", port))
            .Should().ThrowAsync<SocketException>("nothing may listen on the port once the context stopped");
    }
}

/// <summary>The stop-failure tests run apart from the rest of the suite.</summary>
[CollectionDefinition(nameof(WsStopFailureTests), DisableParallelization = true)]
public sealed class WsStopFailureCollection
{
}
