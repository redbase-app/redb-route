using Azure.Messaging.ServiceBus;
using redb.Route.Abstractions;
using redb.Route.AzureServiceBus;
using redb.Route.Core;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// A consumer whose processor refuses to start lets that processor go: it is disposed, and a later start creates one new
/// processor instead of a second beside a half-started one. Driven by a fake <see cref="ServiceBusClient"/> through the
/// endpoint's <c>ClientSource</c>, no namespace needed.
/// </summary>
public sealed class AzureServiceBusFailedStartTests
{
    private static (AzureServiceBusEndpoint Endpoint, List<ServiceBusProcessor> Processors) Endpoint(bool firstStartFails)
    {
        var processors = new List<ServiceBusProcessor>();
        var client = Substitute.For<ServiceBusClient>();
        client.CreateProcessor(Arg.Any<string>(), Arg.Any<ServiceBusProcessorOptions>()).Returns(_ =>
        {
            var processor = Substitute.For<ServiceBusProcessor>();
            processor.StartProcessingAsync(Arg.Any<CancellationToken>()).Returns(
                firstStartFails && processors.Count == 0
                    ? Task.FromException(new ServiceBusException("entity not found", ServiceBusFailureReason.MessagingEntityNotFound))
                    : Task.CompletedTask);
            processors.Add(processor);
            return processor;
        });

        var endpoint = (AzureServiceBusEndpoint)new AzureServiceBusComponent().CreateEndpoint(
            EndpointUriParser.Parse("asb://orders?connectionString=Endpoint=sb://test"));
        endpoint.ClientSource = () => client;
        return (endpoint, processors);
    }

    [Fact]
    public async Task A_processor_that_fails_to_start_is_disposed_and_the_next_start_creates_one()
    {
        var (endpoint, processors) = Endpoint(firstStartFails: true);
        var consumer = endpoint.CreateConsumer(Substitute.For<IProcessor>());

        var first = () => consumer.Start();
        await first.Should().ThrowAsync<ServiceBusException>();
        processors.Should().ContainSingle();
        await processors[0].Received(1).DisposeAsync();

        await consumer.Start();
        processors.Should().HaveCount(2, "the second start creates one new processor");
        await processors[1].Received(1).StartProcessingAsync(Arg.Any<CancellationToken>());
        await processors[1].DidNotReceive().DisposeAsync();
    }
}
