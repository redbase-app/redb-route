using System.Net.WebSockets;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.WebSocket;

namespace redb.Route.Tests.WebSocket;

/// <summary>
/// A client dropped for a send over sendTimeout may already be gone: on .NET 8 the server socket's Abort then throws
/// ObjectDisposedException, and that must not fail the broadcast to the other clients.
/// </summary>
public sealed class WsAbortTests
{
    [Fact]
    public async Task A_client_whose_connection_is_already_gone_is_dropped_without_failing_the_send()
    {
        var component = new WsComponent();
        var endpoint = (WsEndpoint)component.CreateEndpoint(new EndpointUri("ws", "/127.0.0.1:1/ws", "ws:127.0.0.1:1/ws",
            new Dictionary<string, string> { ["sendTimeout"] = "100" }));
        var consumer = new WsConsumer(endpoint, Substitute.For<IProcessor>(), endpoint.EndpointOptions);

        var sent = await consumer.SendToClientAsync("gone", new GoneSocket(), new byte[1], WebSocketMessageType.Binary,
            CancellationToken.None);

        sent.Should().BeFalse("the client did not take the message and is dropped");
    }

    /// <summary>A socket that never takes a message and whose connection is already disposed when it is aborted.</summary>
    private sealed class GoneSocket : System.Net.WebSockets.WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort() => throw new ObjectDisposedException("Collection", "IFeatureCollection has been disposed.");

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override void Dispose() { }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
            => Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith<WebSocketReceiveResult>(_ => throw new OperationCanceledException(), TaskScheduler.Default);

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
            => Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
