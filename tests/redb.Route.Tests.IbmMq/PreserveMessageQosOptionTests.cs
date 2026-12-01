using redb.Route.Core;
using redb.Route.IbmMq;
using IbmMqDsl = redb.Route.IbmMq.Wmq;

namespace redb.Route.Tests.IbmMq;

/// <summary>
/// <c>preserveMessageQos</c> (Apache Camel's name): off by default, set from the URI and the builder; an ordinary put
/// carries the reply-to headers only with it, the correlation id always.
/// </summary>
public sealed class PreserveMessageQosOptionTests
{
    [Fact]
    public void Off_by_default()
        => new IbmMqEndpointOptions().PreserveMessageQos.Should().BeFalse();

    [Fact]
    public void Set_from_the_uri()
    {
        var options = new IbmMqEndpointOptions();
        options.BindFromUri(EndpointUriParser.Parse("wmq:Q?preserveMessageQos=true").RawParameters);

        options.PreserveMessageQos.Should().BeTrue();
    }

    [Fact]
    public void Set_by_the_builder()
    {
        IbmMqDsl.Queue("Q").PreserveMessageQos().Build().Should().Contain("preserveMessageQos=true");
        IbmMqDsl.Queue("Q").Build().Should().NotContain("preserveMessageQos");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_ordinary_put_carries_the_reply_to_only_with_the_option(bool preserve)
    {
        var exchange = new Exchange(new Message("body"));
        exchange.In.Headers[IbmMqHeaders.ReplyToQueue] = "SENDER.REPLIES";
        exchange.In.Headers[IbmMqHeaders.ReplyToQueueManager] = "QM.SENDER";
        exchange.In.Headers[IbmMqHeaders.CorrelId] = "0102030405060708090A0B0C0D0E0F101112131415161718";

        var message = IbmMqMessageHelper.BuildOutgoingMessage(
            exchange, new IbmMqEndpointOptions { PreserveMessageQos = preserve }, new IbmMqHeaderFilterStrategy());

        message.ReplyToQueueName.Trim().Should().Be(preserve ? "SENDER.REPLIES" : "");
        message.ReplyToQueueManagerName.Trim().Should().Be(preserve ? "QM.SENDER" : "");
        message.CorrelationId.Should().Equal(Enumerable.Range(1, 24).Select(i => (byte)i));
    }
}
