using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Tcp;

namespace redb.Route.Tests.Tcp;

/// <summary>
/// A length-prefixed frame is bounded by maxFrameSize, and the memory a frame takes follows the bytes that came, not the
/// length its header names.
/// </summary>
public sealed class TcpFrameLimitTests
{
    private static byte[] Header(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, length);
        return header;
    }

    [Fact]
    public void MaxFrameSize_defaults_to_32_MB_and_refuses_a_negative_value()
    {
        new TcpEndpointOptions().MaxFrameSize.Should().Be(32 * 1024 * 1024);

        var act = () => new TcpEndpointOptions { MaxFrameSize = -1 }.Validate();
        act.Should().Throw<ArgumentException>().WithMessage("*maxFrameSize*");
    }

    [Fact]
    public async Task A_frame_over_the_limit_is_refused_by_its_header()
    {
        var stream = new MemoryStream([.. Header(1001), .. new byte[10]]);

        var act = () => TcpCodec.ReadMessageAsync(stream, TcpFraming.LengthPrefixed, "\n", 8192, 1000, CancellationToken.None);

        (await act.Should().ThrowAsync<TcpFrameLimitException>()).Which.Message.Should().Contain("maxFrameSize");
    }

    [Fact]
    public async Task A_frame_at_the_limit_is_read()
    {
        var payload = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
        var stream = new MemoryStream([.. Header(1000), .. payload]);

        var read = await TcpCodec.ReadMessageAsync(stream, TcpFraming.LengthPrefixed, "\n", 8192, 1000, CancellationToken.None);

        read.Should().Equal(payload);
    }

    [Fact]
    public async Task A_header_alone_takes_no_memory_for_the_length_it_names()
    {
        // Without a limit, a header naming 100 MB followed by ten bytes and the end of the connection.
        var stream = new MemoryStream([.. Header(100 * 1024 * 1024), .. new byte[10]]);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var read = await TcpCodec.ReadMessageAsync(stream, TcpFraming.LengthPrefixed, "\n", 8192, 0, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        read.Should().BeNull("the connection ended inside the frame");
        allocated.Should().BeLessThan(1024 * 1024, "the buffer grows with the bytes that came");
    }

    [Fact]
    public async Task A_large_frame_within_the_limit_is_read_whole()
    {
        var payload = Enumerable.Range(0, 3 * 1024 * 1024 + 17).Select(i => (byte)(i * 7)).ToArray();
        var stream = new MemoryStream([.. Header(payload.Length), .. payload]);

        var read = await TcpCodec.ReadMessageAsync(stream, TcpFraming.LengthPrefixed, "\n", 8192, 0, CancellationToken.None);

        read.Should().Equal(payload);
    }

    [Fact]
    public async Task A_reply_over_the_limit_fails_the_send_and_the_next_send_opens_a_new_connection()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var accepted = 0;
        var serving = Task.Run(async () =>
        {
            // The first connection answers with a header over the limit, the second with a frame within it.
            for (var i = 0; i < 2; i++)
            {
                using var client = await server.AcceptTcpClientAsync();
                Interlocked.Increment(ref accepted);
                var stream = client.GetStream();
                var request = new byte[4];
                await stream.ReadExactlyAsync(request);
                await stream.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32BigEndian(request)]);
                if (i == 0)
                    await stream.WriteAsync(Header(5000));
                else
                    await stream.WriteAsync((byte[])[.. Header(2), (byte)'o', (byte)'k']);
                await stream.FlushAsync();
                var rest = new byte[1];
                await stream.ReadAsync(rest);
            }
        });

        var component = new TcpComponent();
        var endpoint = (TcpEndpoint)component.CreateEndpoint(new EndpointUri("tcp", $"/127.0.0.1:{port}",
            $"tcp:127.0.0.1:{port}",
            new Dictionary<string, string> { ["framing"] = "LengthPrefixed", ["inOut"] = "true", ["maxFrameSize"] = "1000" }));
        var producer = new TcpProducer(endpoint, endpoint.EndpointOptions);
        await producer.Start();
        try
        {
            var first = Exchange.Create(new Message("a"), null);
            var act = () => producer.Process(first);
            (await act.Should().ThrowAsync<TcpFrameLimitException>()).Which.Message.Should().Contain("maxFrameSize");

            var second = Exchange.Create(new Message("b"), null);
            await producer.Process(second);
            second.Out!.Body.Should().BeEquivalentTo("ok"u8.ToArray());
            accepted.Should().Be(2);
        }
        finally
        {
            await producer.Stop();
            server.Stop();
            await serving.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task The_consumer_closes_a_connection_whose_frame_is_over_the_limit_and_names_the_option()
    {
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        var log = new TestLog();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(log));
        await using var context = new RouteContext("tcp-frame-limit", loggers);
        var component = new TcpComponent();
        context.AddComponent(component);
        var endpoint = (TcpEndpoint)component.CreateEndpoint(new EndpointUri("tcp", $"/127.0.0.1:{port}",
            $"tcp:127.0.0.1:{port}", new Dictionary<string, string> { ["framing"] = "LengthPrefixed", ["maxFrameSize"] = "1000" }));

        var processed = 0;
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(_ => { Interlocked.Increment(ref processed); return Task.CompletedTask; });
        var consumer = new TcpConsumer(endpoint, processor, endpoint.EndpointOptions);
        await consumer.Start();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            await stream.WriteAsync(Header(int.MaxValue));
            await stream.FlushAsync();

            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var closed = await stream.ReadAsync(new byte[1], wait.Token);

            closed.Should().Be(0, "the consumer closes the connection");
            processed.Should().Be(0);
            await TestWait.Until(() => !log.Lines.IsEmpty);
            log.Lines.Should().ContainSingle(l => l.StartsWith("Warning") && l.Contains("maxFrameSize"));
        }
        finally
        {
            await consumer.Stop();
        }
    }
}
