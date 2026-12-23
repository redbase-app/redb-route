using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.WebSocket;

namespace redb.Route.Tests.WebSocket;

/// <summary>
/// A WebSocket message is bounded by maxMessageSize on both sides: a larger one closes the connection with 1009.
/// </summary>
public sealed class WsMessageLimitTests : IAsyncLifetime
{
    private readonly int _port = global::redb.Route.Tests.Shared.TestPorts.Next();
    private readonly WarningLog _log = new();
    private ILoggerFactory _loggers = null!;
    private RouteContext _context = null!;
    private WsConsumer? _consumer;
    private readonly ConcurrentQueue<string> _received = new();

    public Task InitializeAsync()
    {
        _loggers = LoggerFactory.Create(b => b.AddProvider(_log));
        _context = new RouteContext("ws-message-limit", _loggers);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_consumer is not null) await _consumer.Stop();
        await _context.DisposeAsync();
        _loggers.Dispose();
    }

    private WsComponent? _component;

    private WsEndpoint Endpoint(Dictionary<string, string> parameters)
    {
        if (_component is null)
        {
            _component = new WsComponent();
            _context.AddComponent(_component);
        }
        return (WsEndpoint)_component.CreateEndpoint(
            new EndpointUri("ws", $"/127.0.0.1:{_port}/ws", $"ws:127.0.0.1:{_port}/ws", parameters));
    }

    /// <summary>A server that keeps the text it gets and, with inOut, answers "big" with 3000 characters.</summary>
    private async Task StartServer(Dictionary<string, string> parameters)
    {
        var endpoint = Endpoint(parameters);
        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var exchange = ci.Arg<IExchange>();
                var text = (string)exchange.In.Body!;
                _received.Enqueue(text);
                exchange.Out = new Message(text == "big" ? new string('x', 3000) : "ok");
                return Task.CompletedTask;
            });
        _consumer = new WsConsumer(endpoint, processor, endpoint.EndpointOptions);
        await _consumer.Start();
    }

    [Fact]
    public void MaxMessageSize_defaults_to_32_MB_and_refuses_a_negative_value()
    {
        new WsEndpointOptions().MaxMessageSize.Should().Be(32 * 1024 * 1024);

        var act = () => new WsEndpointOptions { MaxMessageSize = -1 }.Validate();
        act.Should().Throw<ArgumentException>().WithMessage("*maxMessageSize*");
    }

    [Fact]
    public async Task The_consumer_closes_with_1009_on_a_message_over_the_limit_and_names_the_option()
    {
        await StartServer(new Dictionary<string, string> { ["maxMessageSize"] = "1000" });
        using var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/ws"), CancellationToken.None);

        await client.SendAsync(Encoding.UTF8.GetBytes(new string('a', 1000)), WebSocketMessageType.Text, true, CancellationToken.None);
        // Over the limit only together: two frames of one message.
        await client.SendAsync(Encoding.UTF8.GetBytes(new string('b', 600)), WebSocketMessageType.Text, false, CancellationToken.None);
        await client.SendAsync(Encoding.UTF8.GetBytes(new string('b', 600)), WebSocketMessageType.Text, true, CancellationToken.None);

        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await client.ReceiveAsync(new byte[16], wait.Token);

        result.MessageType.Should().Be(WebSocketMessageType.Close);
        client.CloseStatus.Should().Be(WebSocketCloseStatus.MessageTooBig);
        _received.Should().Equal(new string('a', 1000));
        await TestWait.Until(() => !_log.Lines.IsEmpty);
        _log.Lines.Should().ContainSingle(l => l.StartsWith("Warning") && l.Contains("maxMessageSize"));
    }

    [Fact]
    public async Task A_reply_over_the_limit_fails_the_send_and_the_next_send_opens_a_new_connection()
    {
        await StartServer(new Dictionary<string, string> { ["inOut"] = "true" });
        var endpoint = Endpoint(new Dictionary<string, string> { ["inOut"] = "true", ["maxMessageSize"] = "1000" });
        var producer = (WsProducer)endpoint.CreateProducer();
        await producer.Start();
        try
        {
            var act = () => producer.Process(Exchange.Create(new Message("big"), null));
            (await act.Should().ThrowAsync<WsMessageLimitException>()).Which.Message.Should().Contain("maxMessageSize");

            var second = Exchange.Create(new Message("small"), null);
            await producer.Process(second);
            second.Out!.Body.Should().Be("ok");
        }
        finally
        {
            await producer.Stop();
        }
    }

    private sealed class WarningLog : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose() { }

        private sealed class Logger(WarningLog log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                    log.Lines.Enqueue($"{logLevel}: {formatter(state, exception)} {exception?.Message}");
            }
        }
    }
}
