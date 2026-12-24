using redb.Route.Abstractions;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.Http;
using redb.Route.WebSocket;

namespace redb.Route.Tests.WebSocket;

/// <summary>
/// A producer with <c>reconnect=true</c> whose server goes away and comes back: the send after the server is back goes
/// through. A failed send used to leave the connection reading open, so every later send failed on it.
/// </summary>
public sealed class WsProducerReconnectTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private readonly int _port = global::redb.Route.Tests.Shared.TestPorts.Next();
    private readonly SharedHttpServerManager _manager = new();
    private RouteContext? _server;
    private int _received;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await StopServerAsync();
        await _manager.DisposeAsync();
    }

    [Fact]
    public async Task With_reconnect_on_the_send_after_the_server_is_back_goes_through()
    {
        await StartServerAsync();
        var uri = $"ws://127.0.0.1:{_port}/feed?reconnect=true&reconnectInterval=200&connectTimeout=1000";
        await using var context = new RouteContext(options: new RouteEngineOptions { ShutdownTimeout = TimeSpan.FromSeconds(5) });
        context.AddComponent(new WsComponent());
        context.AddRoutes(r => r.From("direct://send").To(uri));
        await context.Start();
        await SendAsync(context, "before");

        await StopServerAsync();
        var gone = () => SendAsync(context, "while gone");
        await gone.Should().ThrowAsync<Exception>("the server is gone");

        await StartServerAsync();
        (await SendUntilAsync(context, "after")).Should().BeTrue("the producer reconnects once the server is back");
    }

    private async Task StartServerAsync()
    {
        var server = new RouteContext(options: new RouteEngineOptions { ShutdownTimeout = TimeSpan.FromSeconds(5) });
        server.AddComponent(new WsComponent { ServerManager = _manager });
        server.AddRoutes(r => r.From($"ws://127.0.0.1:{_port}/feed").Process(_ => Interlocked.Increment(ref _received)));
        await server.Start();
        _server = server;
    }

    private async Task StopServerAsync()
    {
        var server = _server;
        _server = null;
        if (server is not null)
            await server.DisposeAsync();
    }

    private static async Task SendAsync(RouteContext context, string body)
    {
        using var template = new ProducerTemplate(context);
        template.Start();
        var exchange = new Exchange(new Message(body));
        await template.SendAsync("direct://send", exchange).WaitAsync(Wait);
        if (exchange.Exception is { } failure)
            throw failure;
    }

    private static async Task<bool> SendUntilAsync(RouteContext context, string body)
    {
        // Short of the server's own stop: a send that waits for the server (the reconnect loop) also ends here.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await SendAsync(context, body);
                return true;
            }
            catch (Exception)
            {
                await Task.Delay(200);
            }
        }
        return false;
    }
}
