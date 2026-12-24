using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.AzureServiceBus;
using redb.Route.Core;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// The producer's name in its error texts and log lines is the masked endpoint URI: the SharedAccessKey of the connection
/// string in the URI is never shown. Driven by a fake <see cref="ServiceBusClient"/> through the endpoint's
/// <c>ClientSource</c>, no namespace needed.
/// </summary>
public sealed class AzureServiceBusProducerNameTests
{
    private const string Key = "TopSecretSasKey123";
    private const string Uri = "asb://orders?connectionString=Endpoint=sb://test.local/;SharedAccessKeyName=send;SharedAccessKey=" + Key;

    private static ServiceBusClient ClientWhoseBatchTakesNothing()
    {
        var sender = Substitute.For<ServiceBusSender>();
        sender.CreateMessageBatchAsync(Arg.Any<CreateMessageBatchOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
            new ValueTask<ServiceBusMessageBatch>(ServiceBusModelFactory.ServiceBusMessageBatch(
                1024, new List<ServiceBusMessage>(), tryAddCallback: _ => false)));
        var client = Substitute.For<ServiceBusClient>();
        client.CreateSender(Arg.Any<string>()).Returns(sender);
        return client;
    }

    [Fact]
    public async Task The_is_stopped_text_does_not_show_the_key()
    {
        var endpoint = (AzureServiceBusEndpoint)new AzureServiceBusComponent().CreateEndpoint(EndpointUriParser.Parse(Uri));
        var producer = (AzureServiceBusProducer)endpoint.CreateProducer();

        var send = () => producer.SendAsOneBatchAsync([new ServiceBusMessage("a")], "a list", CancellationToken.None);

        var thrown = await send.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain("is stopped").And.NotContain(Key).And.Contain("connectionString=****");
    }

    [Fact]
    public async Task The_batch_too_large_text_does_not_show_the_key()
    {
        var endpoint = (AzureServiceBusEndpoint)new AzureServiceBusComponent().CreateEndpoint(EndpointUriParser.Parse(Uri));
        endpoint.ClientSource = ClientWhoseBatchTakesNothing;
        var producer = (AzureServiceBusProducer)endpoint.CreateProducer();
        await producer.Start();

        var send = () => producer.SendAsOneBatchAsync([new ServiceBusMessage("a")], "a list", CancellationToken.None);

        var thrown = await send.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain("do not fit in one Service Bus batch").And.NotContain(Key);
        await producer.Stop();
    }

    [Fact]
    public async Task A_send_that_fails_in_a_route_shows_the_key_neither_in_the_log_nor_to_the_caller()
    {
        var capture = new LineCapture();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Debug));
        await using var context = new RouteContext(loggerFactory: loggerFactory);
        context.AddComponent(new AzureServiceBusComponent());
        ((AzureServiceBusEndpoint)context.GetEndpoint(Uri)).ClientSource = ClientWhoseBatchTakesNothing;
        // In a transaction the send is deferred to the commit, and the failure of the deferred send is logged with its text.
        context.AddRoutes(r => r.From("direct:in").RouteId("to-asb")
            .Transaction().Retry(1, TimeSpan.Zero)
                .To(Uri)
            .EndTransaction());
        await context.Start();

        Exception? failure = null;
        using (var template = new ProducerTemplate(context))
        {
            template.Start();
            try
            {
                var result = await template.RequestAsync("direct:in", new Exchange(new Message(new List<string> { "a", "b" })));
                failure = result.Exception;
            }
            catch (Exception ex) { failure = ex; }
        }
        await context.Stop();

        capture.Lines.Should().Contain(l => l.Contains("do not fit in one Service Bus batch", StringComparison.Ordinal),
            "the failure is logged");
        capture.Lines.Should().NotContain(l => l.Contains(Key, StringComparison.Ordinal));
        failure.Should().NotBeNull("the batch takes nothing, so the send fails");
        for (var ex = failure; ex is not null; ex = ex.InnerException)
            ex.Message.Should().NotContain(Key);
    }

    /// <summary>Every log line with its exception chain, as a log sink writes it.</summary>
    private sealed class LineCapture : ILoggerProvider
    {
        private readonly List<string> _lines = new();

        public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToArray(); } }

        public ILogger CreateLogger(string categoryName) => new Sink(this);

        public void Dispose() { }

        private sealed class Sink(LineCapture owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var line = formatter(state, exception) + (exception is null ? "" : " | " + exception);
                lock (owner._lines) owner._lines.Add(line);
            }
        }
    }
}
