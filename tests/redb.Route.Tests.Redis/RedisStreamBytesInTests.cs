using redb.Route.Redis;
using StackExchange.Redis;

namespace redb.Route.Tests.Redis;

/// <summary>
/// A stream entry reaches the route as its fields, an object body the core counts as 0 bytes, so the consumer counts the
/// entry's bytes itself: every field name and value as Redis holds them. Found by the conformance set on the stand
/// (BytesIn stayed 0).
/// </summary>
public sealed class RedisStreamBytesInTests
{
    [Fact]
    public void EntryBytes_CountsEveryFieldNameAndValue()
    {
        var entry = new StreamEntry("1-0", [new NameValueEntry("data", "hello"), new NameValueEntry("ts", "12")]);

        RedisConsumer.EntryBytes(entry).Should().Be(4 + 5 + 2 + 2);
    }

    [Fact]
    public void EntryBytes_CountsUtf8Bytes()
    {
        var entry = new StreamEntry("1-0", [new NameValueEntry("d", "é")]);

        RedisConsumer.EntryBytes(entry).Should().Be(1 + 2);
    }
}
