using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Redis;
using StackExchange.Redis;

namespace redb.Route.Tests.Redis;

/// <summary>
/// The endpoint keeps its one multiplexer while Redis is down: the multiplexer reconnects by itself. A new one per start
/// attempt of a consumer was never closed. The multiplexer is a substitute, no Redis needed.
/// </summary>
public sealed class RedisEndpointConnectionTests
{
    [Fact]
    public async Task Start_attempts_while_Redis_is_down_reuse_the_one_multiplexer()
    {
        var connection = Substitute.For<IConnectionMultiplexer>();
        var database = Substitute.For<IDatabase>();
        connection.GetDatabase(Arg.Any<int>(), Arg.Any<object?>()).Returns(database);
        connection.IsConnected.Returns(false);
        database.PingAsync(Arg.Any<CommandFlags>()).Returns<TimeSpan>(_ =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "It was not possible to connect"));
        var opened = 0;
        var endpoint = (RedisEndpoint)new RedisComponent().CreateEndpoint(
            EndpointUriParser.Parse("redis:BLPOP:orders?connectionString=localhost%3A1"));
        endpoint.Connect = _ =>
        {
            Interlocked.Increment(ref opened);
            return Task.FromResult(connection);
        };
        var consumer = endpoint.CreateConsumer(Substitute.For<IProcessor>());

        for (var attempt = 0; attempt < 3; attempt++)
            await consumer.Invoking(c => c.Start()).Should().ThrowAsync<InvalidOperationException>();

        opened.Should().Be(1, "a multiplexer that is not connected reconnects by itself; a new one per attempt was never closed");
    }
}
