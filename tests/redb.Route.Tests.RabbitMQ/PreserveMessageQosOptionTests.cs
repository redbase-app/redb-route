using redb.Route.Core;
using redb.Route.RabbitMQ;

namespace redb.Route.Tests.RabbitMQ;

/// <summary><c>preserveMessageQos</c> (Apache Camel's name): off by default, set from the URI and the builder.</summary>
public sealed class PreserveMessageQosOptionTests
{
    [Fact]
    public void Off_by_default()
        => new RabbitMQEndpointOptions().PreserveMessageQos.Should().BeFalse();

    [Fact]
    public void Set_from_the_uri()
    {
        var options = new RabbitMQEndpointOptions();
        options.BindFromUri(EndpointUriParser.Parse("rabbitmq://q?preserveMessageQos=true").RawParameters);

        options.PreserveMessageQos.Should().BeTrue();
    }

    [Fact]
    public void Set_by_the_builder()
    {
        Rabbit.Queue("q").PreserveMessageQos().Build().Should().Contain("preserveMessageQos=true");
        Rabbit.Queue("q").Build().Should().NotContain("preserveMessageQos");
    }
}
