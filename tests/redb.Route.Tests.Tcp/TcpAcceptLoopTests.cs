using System.Net;
using System.Net.Sockets;
using System.Text;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Tcp;

namespace redb.Route.Tests.Tcp;

/// <summary>
/// One client's failure does not end the accept loop: connections reset right after they open leave the server
/// accepting, and their places under maxConnections come back.
/// </summary>
public sealed class TcpAcceptLoopTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Connections_reset_right_after_they_open_leave_the_server_serving(int maxConnections)
    {
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        var component = new TcpComponent();
        var parameters = new Dictionary<string, string> { ["keepAlive"] = "true", ["noDelay"] = "true" };
        if (maxConnections > 0) parameters["maxConnections"] = maxConnections.ToString();
        var endpoint = (TcpEndpoint)component.CreateEndpoint(new EndpointUri("tcp", $"/127.0.0.1:{port}",
            $"tcp:127.0.0.1:{port}", parameters));

        var processed = 0;
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(_ => { Interlocked.Increment(ref processed); return Task.CompletedTask; });
        var consumer = new TcpConsumer(endpoint, processor, endpoint.EndpointOptions);
        await consumer.Start();
        try
        {
            for (var i = 0; i < 200; i++)
            {
                var reset = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await reset.ConnectAsync(IPAddress.Loopback, port);
                reset.LingerState = new LingerOption(true, 0);
                reset.Close();
            }

            await TestWait.Until(() => consumer.ActiveConnections == 0);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes("hello\n"));

            await TestWait.Until(() => Volatile.Read(ref processed) == 1);
        }
        finally
        {
            await consumer.Stop();
        }
    }
}
