using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Tcp;

namespace redb.Route.Tests.Tcp;

/// <summary>
/// TextLine reads: bounded by maxLineLength, read in chunks with the rest kept for the next line, and a delimiter whose
/// start repeats inside it is found.
/// </summary>
public sealed class TcpLineLimitTests
{
    /// <summary>A stream that counts its reads.</summary>
    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public int Reads { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private static TcpLineReader Reader(Stream stream, string delimiter = "\n", int chunk = 8192, int max = 1024 * 1024)
        => new(stream, Encoding.UTF8.GetBytes(delimiter), chunk, max);

    [Fact]
    public void MaxLineLength_defaults_to_1_MB_and_refuses_a_negative_value()
    {
        new TcpEndpointOptions().MaxLineLength.Should().Be(1024 * 1024);

        var act = () => new TcpEndpointOptions { MaxLineLength = -1 }.Validate();
        act.Should().Throw<ArgumentException>().WithMessage("*maxLineLength*");
    }

    [Fact]
    public async Task A_delimiter_whose_start_repeats_inside_it_is_found()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("xaaabyy"));

        var line = await TcpCodec.ReadMessageAsync(stream, TcpFraming.TextLine, "aab", 8192, CancellationToken.None);

        Encoding.UTF8.GetString(line!).Should().Be("xa");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8192)]
    public async Task Lines_are_read_whole_whatever_the_chunk_size(int chunk)
    {
        var reader = Reader(new MemoryStream(Encoding.UTF8.GetBytes("one\r\ntwo\r\n\r\nxaaab\r\ntail")), "\r\n", chunk);

        var lines = new List<string>();
        while (await reader.ReadAsync(CancellationToken.None) is { } line)
            lines.Add(Encoding.UTF8.GetString(line));

        lines.Should().Equal("one", "two", "", "xaaab", "tail");
    }

    [Fact]
    public async Task Lines_are_read_in_chunks_not_byte_by_byte()
    {
        var text = string.Concat(Enumerable.Range(0, 100).Select(i => $"line {i}\n"));
        var stream = new CountingStream(Encoding.UTF8.GetBytes(text));
        var reader = Reader(stream, chunk: 4096);

        var count = 0;
        while (await reader.ReadAsync(CancellationToken.None) is not null) count++;

        count.Should().Be(100);
        stream.Reads.Should().BeLessThan(5, "the rest of a chunk serves the next lines");
    }

    [Fact]
    public async Task A_line_at_the_limit_is_read_and_one_over_it_is_refused()
    {
        var reader = Reader(new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 100) + "\n" + new string('b', 101) + "\n")),
            max: 100, chunk: 16);

        (await reader.ReadAsync(CancellationToken.None))!.Length.Should().Be(100);
        var act = () => reader.ReadAsync(CancellationToken.None);
        (await act.Should().ThrowAsync<TcpFrameLimitException>()).Which.Message.Should().Contain("maxLineLength");
    }

    [Fact]
    public async Task A_line_without_a_delimiter_is_refused_once_it_passes_the_limit()
    {
        // An endless line: the reader stops at the limit instead of holding all of it.
        var stream = new CountingStream(new byte[10 * 1024 * 1024]);
        var reader = Reader(stream, max: 64 * 1024, chunk: 8192);

        var act = () => reader.ReadAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<TcpFrameLimitException>()).Which.Message.Should().Contain("maxLineLength");
        stream.Position.Should().BeLessThan(128 * 1024);
    }

    [Fact]
    public async Task The_consumer_closes_a_connection_whose_line_is_over_the_limit_and_names_the_option()
    {
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        var log = new TestLog();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(log));
        await using var context = new RouteContext("tcp-line-limit", loggers);
        var component = new TcpComponent();
        context.AddComponent(component);
        var endpoint = (TcpEndpoint)component.CreateEndpoint(new EndpointUri("tcp", $"/127.0.0.1:{port}",
            $"tcp:127.0.0.1:{port}", new Dictionary<string, string> { ["textLine"] = "true", ["maxLineLength"] = "1000" }));

        var lines = new List<string>();
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(ci => { lock (lines) lines.Add((string)ci.Arg<IExchange>().In.Body!); return Task.CompletedTask; });
        var consumer = new TcpConsumer(endpoint, processor, endpoint.EndpointOptions);
        await consumer.Start();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("first\nsecond\n" + new string('x', 5000)));
            await stream.FlushAsync();

            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var closed = await stream.ReadAsync(new byte[1], wait.Token);

            closed.Should().Be(0, "the consumer closes the connection");
            lock (lines) lines.Should().Equal("first", "second");
            await TestWait.Until(() => !log.Lines.IsEmpty);
            log.Lines.Should().ContainSingle(l => l.StartsWith("Warning") && l.Contains("maxLineLength"));
        }
        finally
        {
            await consumer.Stop();
        }
    }

    [Fact]
    public async Task A_reply_line_over_the_limit_fails_the_send_and_the_next_send_opens_a_new_connection()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var accepted = 0;
        var serving = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var client = await server.AcceptTcpClientAsync();
                Interlocked.Increment(ref accepted);
                var stream = client.GetStream();
                var request = new byte[2]; // "a\n" or "b\n"
                await stream.ReadExactlyAsync(request);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(i == 0 ? new string('x', 3000) + "\n" : "ok\n"));
                await stream.FlushAsync();
                await stream.ReadAsync(new byte[1]);
            }
        });

        var component = new TcpComponent();
        var endpoint = (TcpEndpoint)component.CreateEndpoint(new EndpointUri("tcp", $"/127.0.0.1:{port}",
            $"tcp:127.0.0.1:{port}",
            new Dictionary<string, string> { ["textLine"] = "true", ["inOut"] = "true", ["maxLineLength"] = "1000" }));
        var producer = new TcpProducer(endpoint, endpoint.EndpointOptions);
        await producer.Start();
        try
        {
            var act = () => producer.Process(Exchange.Create(new Message("a"), null));
            (await act.Should().ThrowAsync<TcpFrameLimitException>()).Which.Message.Should().Contain("maxLineLength");

            var second = Exchange.Create(new Message("b"), null);
            await producer.Process(second);
            second.Out!.Body.Should().Be("ok");
            accepted.Should().Be(2);
        }
        finally
        {
            await producer.Stop();
            server.Stop();
            await serving.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
