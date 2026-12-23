using Azure.Messaging.ServiceBus;
using redb.Route.Abstractions;
using redb.Route.AzureServiceBus;
using redb.Route.Core;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// The producer's name in its error texts is the masked endpoint URI: the SharedAccessKey of the connection string in the
/// URI is never shown. No namespace needed: the producer is not started.
/// </summary>
public sealed class AzureServiceBusProducerNameTests
{
    private const string Key = "TopSecretSasKey123";
    private const string Uri = "asb://orders?connectionString=Endpoint=sb://test.local/;SharedAccessKeyName=send;SharedAccessKey=" + Key;

    [Fact]
    public async Task The_is_stopped_text_does_not_show_the_key()
    {
        var endpoint = (AzureServiceBusEndpoint)new AzureServiceBusComponent().CreateEndpoint(EndpointUriParser.Parse(Uri));
        var producer = (AzureServiceBusProducer)endpoint.CreateProducer();

        var send = () => producer.SendAsOneBatchAsync([new ServiceBusMessage("a")], "a list", CancellationToken.None);

        var thrown = await send.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Contain("is stopped").And.NotContain(Key).And.Contain("connectionString=****");
    }
}
