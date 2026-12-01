using IBM.XMS;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.IbmMq;

namespace redb.Route.Tests.IbmMq;

/// <summary>
/// An XMS listener consumer whose start fails part-way (the connection and the first worker's session are up, the second
/// session is refused) closes what came up, and a later start opens one connection. Driven by a fake XMS connection
/// through the endpoint's <c>XmsConnectionSource</c>, no broker needed (<see cref="IbmMqXmsFailedStartTests"/> proves the
/// same against a real one).
/// </summary>
public sealed class IbmMqXmsFailedStartUnitTests
{
    private sealed record FakeConnection(IConnection Connection, ISession Session, IMessageConsumer Consumer);

    private static FakeConnection Fake(bool refuseSecondSession)
    {
        var connection = Substitute.For<IConnection>();
        var session = Substitute.For<ISession>();
        var consumer = Substitute.For<IMessageConsumer>();
        session.CreateQueue(Arg.Any<string>()).Returns(Substitute.For<IDestination>());
        session.CreateConsumer(Arg.Any<IDestination>()).Returns(consumer);
        var sessions = 0;
        connection.CreateSession(Arg.Any<bool>(), Arg.Any<AcknowledgeMode>()).Returns(_ =>
            ++sessions == 2 && refuseSecondSession ? throw new XMSException("MQRC_NOT_AUTHORIZED") : session);
        return new FakeConnection(connection, session, consumer);
    }

    [Fact]
    public async Task A_start_refused_part_way_closes_what_came_up_and_the_next_start_opens_one_connection()
    {
        var endpoint = (IbmMqEndpoint)new IbmMqComponent().CreateEndpoint(EndpointUriParser.Parse(
            "wmq:DEV.QUEUE.1?host=mq.invalid&port=1414&channel=DEV.APP.SVRCONN&queueManager=QM1&receiveMode=listener&concurrentConsumers=2"));
        var failing = Fake(refuseSecondSession: true);
        var working = Fake(refuseSecondSession: false);
        var opened = new Queue<FakeConnection>([failing, working]);
        var opens = 0;
        endpoint.XmsConnectionSource = () => { opens++; return opened.Dequeue().Connection; };
        var consumer = (IbmMqConsumer)endpoint.CreateConsumer(Substitute.For<IProcessor>());

        var first = () => consumer.Start();
        await first.Should().ThrowAsync<XMSException>();
        failing.Consumer.Received(1).Close();
        failing.Session.Received(1).Close();
        failing.Connection.Received(1).Close();

        await consumer.Start();
        opens.Should().Be(2, "the second start opens one connection, none is left from the first");
        working.Connection.Received(1).Start();
        working.Connection.DidNotReceive().Close();
        await consumer.Stop();
        working.Connection.Received(1).Close();
    }
}
