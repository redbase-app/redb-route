using redb.Route.Core;
using redb.Route.Sqs;
using redb.Route.Tests.Shared;

namespace redb.Route.Tests.Sqs;

/// <summary>An SQS or SNS body stream that allows only asynchronous reads (Kestrel's request body) is read asynchronously.</summary>
public sealed class SqsAsyncOnlyBodyTests
{
    [Fact]
    public async Task An_async_only_stream_is_sent_as_its_text()
    {
        var exchange = new Exchange(new Message(new AsyncOnlyStream("""{"order":"Café"}""")));

        (await AwsClientSupport.ReadTextBodyAsync(exchange, CancellationToken.None)).Should().Be("""{"order":"Café"}""");
        exchange.In.Body.Should().BeOfType<byte[]>();
    }
}
