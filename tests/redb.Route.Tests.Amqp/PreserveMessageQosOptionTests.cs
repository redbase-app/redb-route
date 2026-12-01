using redb.Route.Amqp;
using redb.Route.Core;

namespace redb.Route.Tests.Amqp;

/// <summary><c>preserveMessageQos</c> (Apache Camel's name): off by default, set from the URI and the builder.</summary>
public sealed class PreserveMessageQosOptionTests
{
    [Fact]
    public void Off_by_default()
        => new AmqpEndpointOptions().PreserveMessageQos.Should().BeFalse();

    [Fact]
    public void Set_from_the_uri()
    {
        var options = new AmqpEndpointOptions();
        options.BindFromUri(EndpointUriParser.Parse("amqp://q?preserveMessageQos=true").RawParameters);

        options.PreserveMessageQos.Should().BeTrue();
    }

    [Fact]
    public void Set_by_the_builder()
    {
        AmqpDsl.Address("q").PreserveMessageQos().Build().Should().Contain("preserveMessageQos=true");
        AmqpDsl.Address("q").Build().Should().NotContain("preserveMessageQos");
    }
}
