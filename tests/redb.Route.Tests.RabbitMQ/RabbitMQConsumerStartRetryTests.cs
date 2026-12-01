using System.Net;
using System.Net.Sockets;
using redb.Route.Abstractions;
using redb.Route.Configuration;
using redb.Route.Core;
using redb.Route.RabbitMQ;

namespace redb.Route.Tests.RabbitMQ;

/// <summary>
/// A RabbitMQ consumer whose broker is not up when the context starts is started again by the context's consumer
/// start retry and then receives. The broker "comes up" as a TCP forwarder to the real broker that starts listening
/// only after the context has started, so the broker itself is never stopped. Expects RabbitMQ at localhost:5672
/// (admin/admin).
/// </summary>
[Trait("Category", "Integration")]
public sealed class RabbitMQConsumerStartRetryTests
{
    /// <summary>Forwards every connection on <see cref="Port"/> to the broker, once <see cref="Open"/> is called.</summary>
    private sealed class LateBroker : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private TcpListener? _listener;
        private Task? _accept;

        public int Port { get; } = FreePort();

        public void Open()
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();
            _accept = AcceptAsync(_listener, _cts.Token);
        }

        private static async Task AcceptAsync(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(ct); }
                catch (Exception) { return; }
                _ = ForwardAsync(client, ct);
            }
        }

        private static async Task ForwardAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            using (var broker = new TcpClient())
            {
                try
                {
                    await broker.ConnectAsync("localhost", 5672, ct);
                    var a = client.GetStream();
                    var b = broker.GetStream();
                    await Task.WhenAny(a.CopyToAsync(b, ct), b.CopyToAsync(a, ct));
                }
                catch (Exception)
                {
                    // A closed side ends the forward.
                }
            }
        }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener?.Stop();
            if (_accept is not null)
                await _accept;
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task A_consumer_whose_broker_was_down_at_start_receives_once_the_broker_is_up()
    {
        await using var broker = new LateBroker();
        var queue = $"late-broker-{Guid.NewGuid():N}";
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var context = new RouteContext(options: new RouteEngineOptions
        {
            ShutdownTimeout = TimeSpan.FromSeconds(5),
            ConsumerStartRetry = new ConsumerStartRetryOptions
            {
                Delay = TimeSpan.FromMilliseconds(200),
                Multiplier = 1.0,
                MaxDelay = TimeSpan.FromMilliseconds(200),
            },
        });
        context.AddComponent(new RabbitMQComponent());
        context.AddRoutes(r => r
            .From($"rabbitmq://{queue}?host=localhost&port={broker.Port}&username=admin&password=admin" +
                  "&declare=true&autoDelete=true")
            .RouteId("late-broker")
            .Process(e => received.TrySetResult(e.In.Body is byte[] bytes
                ? System.Text.Encoding.UTF8.GetString(bytes)
                : e.In.Body?.ToString() ?? "")));
        context.AddRoutes(r => r
            .From("direct://send")
            .To($"rabbitmq://{queue}?host=localhost&port=5672&username=admin&password=admin&declare=true&autoDelete=true"));

        await context.Start();
        context.GetRoute("late-broker")!.Status.Should().Be(RouteStatus.Errored, "nothing listens on the broker port yet");

        await Task.Delay(600);
        context.GetRoute("late-broker")!.Status.Should().Be(RouteStatus.Errored, "the broker is still down");

        broker.Open();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (context.GetRoute("late-broker")!.Status != RouteStatus.Started)
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the retry starts the consumer once the broker is up");
            await Task.Delay(100);
        }

        var producer = context.GetEndpoint("direct://send").CreateProducer();
        await producer.Start();
        await producer.Process(new Exchange(new Message("after the broker came up")));

        (await received.Task.WaitAsync(TimeSpan.FromSeconds(15))).Should().Be("after the broker came up");
    }
}
