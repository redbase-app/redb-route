using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.SignalR;

namespace redb.Route.Tests.SignalR;

/// <summary>
/// A route error reaches the hub client as a general text: the exception text can carry SQL, paths or names of the
/// inside. <c>detailedErrors=true</c> sends it, a <see cref="HubException"/> thrown by the route keeps its own text, and
/// the full error goes to the log once.
/// </summary>
public sealed class SignalRErrorTextTests : IAsyncLifetime
{
    private const string Inside = "select * from accounts at C:/srv/secret";

    private readonly int _port = global::redb.Route.Tests.Shared.TestPorts.Next();
    private readonly ErrorLog _log = new();
    private ILoggerFactory _loggers = null!;
    private RouteContext _context = null!;
    private SignalRConsumer? _consumer;

    public Task InitializeAsync()
    {
        _loggers = LoggerFactory.Create(b => b.AddProvider(_log));
        _context = new RouteContext("signalr-error-text", _loggers);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_consumer is not null) await _consumer.Stop();
        await _context.DisposeAsync();
        _loggers.Dispose();
    }

    private async Task<HubConnection> StartAsync(Func<IExchange, Task> route, bool detailedErrors = false)
    {
        var component = new SignalRComponent();
        _context.AddComponent(component);
        var parameters = new Dictionary<string, string> { ["inOut"] = "true" };
        if (detailedErrors) parameters["detailedErrors"] = "true";
        var path = $"/127.0.0.1:{_port}/hub";
        var endpoint = (SignalREndpoint)component.CreateEndpoint(new EndpointUri("signalr", path, $"signalr:{path}", parameters));

        var processor = Substitute.For<IProcessor>();
        processor.Process(Arg.Any<IExchange>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<IExchange>().In.Headers.ContainsKey(SignalRHeaders.Event)
                ? Task.CompletedTask
                : route(ci.Arg<IExchange>()));
        _consumer = new SignalRConsumer(endpoint, processor, endpoint.EndpointOptions);
        await _consumer.Start();

        var client = new HubConnectionBuilder().WithUrl($"http://127.0.0.1:{_port}/hub").Build();
        await client.StartAsync();
        return client;
    }

    private static Func<Task> Calling(HubConnection client)
        => () => client.InvokeAsync<object?>("Invoke", "Send", new object?[] { "x" });

    [Fact]
    public async Task A_thrown_route_error_reaches_the_client_as_a_general_text()
    {
        await using var client = await StartAsync(_ => throw new InvalidOperationException(Inside));

        var error = (await Calling(client).Should().ThrowAsync<HubException>()).Which;

        error.Message.Should().NotContain("C:/srv/secret").And.Contain("Send");
        _log.Errors.Count(e => e.Message == Inside).Should().Be(1);
    }

    [Fact]
    public async Task A_route_error_on_the_exchange_reaches_the_client_as_a_general_text()
    {
        await using var client = await StartAsync(ex =>
        {
            ex.Exception = new InvalidOperationException(Inside);
            return Task.CompletedTask;
        });

        var error = (await Calling(client).Should().ThrowAsync<HubException>()).Which;

        error.Message.Should().NotContain("C:/srv/secret");
    }

    [Fact]
    public async Task DetailedErrors_sends_the_exception_text()
    {
        await using var client = await StartAsync(_ => throw new InvalidOperationException(Inside), detailedErrors: true);

        await Calling(client).Should().ThrowAsync<HubException>().WithMessage("*C:/srv/secret*");
    }

    [Fact]
    public async Task A_HubException_of_the_route_keeps_its_text()
    {
        await using var client = await StartAsync(_ => throw new HubException("Quota exceeded for today"));

        await Calling(client).Should().ThrowAsync<HubException>().WithMessage("*Quota exceeded for today*");
    }

    [Fact]
    public async Task The_full_error_goes_to_the_log_once()
    {
        await using var client = await StartAsync(ex =>
        {
            ex.Exception = new InvalidOperationException(Inside);
            return Task.CompletedTask;
        });

        await Calling(client).Should().ThrowAsync<HubException>();

        _log.Errors.Count(e => e.Message == Inside).Should().Be(1);
    }

    private sealed class ErrorLog : ILoggerProvider
    {
        public ConcurrentQueue<Exception> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose() { }

        private sealed class Logger(ErrorLog log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning && exception is not null)
                    log.Errors.Enqueue(exception);
            }
        }
    }
}
