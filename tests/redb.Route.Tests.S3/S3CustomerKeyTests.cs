using System.Net;
using System.Reflection;
using Amazon.S3;
using Amazon.S3.Model;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.S3;

namespace redb.Route.Tests.S3;

/// <summary>
/// An object written with a customer key (SSE-C) and the multipart upload of a large body: what the client is asked
/// to send, against a client stub. S3 takes SSE-C over HTTPS only, so these check the requests, not a server.
/// </summary>
public sealed class S3CustomerKeyTests
{
    // 32 bytes, base64, and the base64 of their MD5: the shape S3 asks for. A test value, not a key in use anywhere.
    private const string CustomerKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";
    private const string CustomerKeyMd5 = "TnRx3fZpD8HC7aX7gZ0P1w==";
    private const int PartSize = 5 * 1024 * 1024;

    private static string Encrypted =>
        $"serverSideEncryption=CustomerKey&customerKeyId={Uri.EscapeDataString(CustomerKey)}&customerKeyMD5={Uri.EscapeDataString(CustomerKeyMd5)}";

    private static (S3Endpoint Endpoint, IAmazonS3 Client) Stand(string parameters)
    {
        var endpoint = (S3Endpoint)new S3Component().CreateEndpoint(EndpointUriParser.Parse(
            $"s3://bucket?serviceUrl=http://localhost:9000&accessKey=k&secretKey=s&{parameters}"));
        var client = Substitute.For<IAmazonS3>();
        typeof(S3Endpoint).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(endpoint, client);
        client.InitiateMultipartUploadAsync(Arg.Any<InitiateMultipartUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new InitiateMultipartUploadResponse { UploadId = "u1" });
        client.UploadPartAsync(Arg.Any<UploadPartRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci => new UploadPartResponse { ETag = "e" + ci.Arg<UploadPartRequest>().PartNumber });
        client.CompleteMultipartUploadAsync(Arg.Any<CompleteMultipartUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new CompleteMultipartUploadResponse { ETag = "done" });
        client.PutObjectAsync(Arg.Any<PutObjectRequest>(), Arg.Any<CancellationToken>())
            .Returns(new PutObjectResponse { ETag = "single" });
        return (endpoint, client);
    }

    private static async Task Put(S3Endpoint endpoint, byte[] body)
    {
        var producer = endpoint.CreateProducer();
        await producer.Start();
        try
        {
            await producer.Process(new Exchange(new Message(body)));
        }
        finally
        {
            await producer.Stop();
        }
    }

    private static T Single<T>(IAmazonS3 client, string method) =>
        client.ReceivedCalls().Where(c => c.GetMethodInfo().Name == method).Select(c => (T)c.GetArguments()[0]!).Single();

    private static byte[] Large => new byte[PartSize + 1];

    private const string Multipart = "keyName=big.bin&multiPartUpload=true&partSize=5242880";

    // ── A multipart upload is written as the single PUT would be ───

    [Fact]
    public async Task A_multipart_upload_starts_with_what_the_single_put_carries()
    {
        var (endpoint, client) = Stand(Multipart + "&" + Encrypted + "&metadata=a%3D1&cannedAcl=PublicRead" +
            "&cacheControl=no-cache&contentDisposition=attachment&contentEncoding=gzip&contentType=application/x-test");

        await Put(endpoint, Large);

        var init = Single<InitiateMultipartUploadRequest>(client, nameof(IAmazonS3.InitiateMultipartUploadAsync));
        init.ServerSideEncryptionCustomerMethod.Should().Be(ServerSideEncryptionCustomerMethod.AES256);
        init.ServerSideEncryptionCustomerProvidedKey.Should().Be(CustomerKey);
        init.ServerSideEncryptionCustomerProvidedKeyMD5.Should().Be(CustomerKeyMd5);
        init.Metadata["a"].Should().Be("1");
        init.CannedACL.Should().Be(S3CannedACL.PublicRead);
        init.Headers.CacheControl.Should().Be("no-cache");
        init.Headers.ContentDisposition.Should().Be("attachment");
        init.Headers.ContentEncoding.Should().Be("gzip");
        init.ContentType.Should().Be("application/x-test");
    }

    [Fact]
    public async Task Every_part_of_a_multipart_upload_carries_the_customer_key()
    {
        var (endpoint, client) = Stand(Multipart + "&" + Encrypted);

        await Put(endpoint, Large);

        var parts = client.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IAmazonS3.UploadPartAsync))
            .Select(c => (UploadPartRequest)c.GetArguments()[0]!).ToList();
        parts.Should().HaveCount(2);
        parts.Should().AllSatisfy(p =>
        {
            p.ServerSideEncryptionCustomerMethod.Should().Be(ServerSideEncryptionCustomerMethod.AES256);
            p.ServerSideEncryptionCustomerProvidedKey.Should().Be(CustomerKey);
            p.ServerSideEncryptionCustomerProvidedKeyMD5.Should().Be(CustomerKeyMd5);
        });
    }

    [Fact]
    public async Task A_conditional_multipart_upload_completes_only_where_no_object_is()
    {
        var (endpoint, client) = Stand(Multipart + "&conditionalWrite=true");

        await Put(endpoint, Large);

        Single<CompleteMultipartUploadRequest>(client, nameof(IAmazonS3.CompleteMultipartUploadAsync))
            .IfNoneMatch.Should().Be("*");
    }

    [Fact]
    public async Task An_existing_object_fails_a_conditional_multipart_upload_as_it_fails_a_single_put_and_the_parts_are_dropped()
    {
        var (multipart, multipartClient) = Stand(Multipart + "&conditionalWrite=true");
        multipartClient.CompleteMultipartUploadAsync(Arg.Any<CompleteMultipartUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns<CompleteMultipartUploadResponse>(_ => throw Exists());
        var (single, singleClient) = Stand("keyName=big.bin&conditionalWrite=true");
        singleClient.PutObjectAsync(Arg.Any<PutObjectRequest>(), Arg.Any<CancellationToken>())
            .Returns<PutObjectResponse>(_ => throw Exists());

        var bigFails = await FluentActions.Awaiting(() => Put(multipart, Large)).Should().ThrowAsync<AmazonS3Exception>();
        var smallFails = await FluentActions.Awaiting(() => Put(single, [1, 2, 3])).Should().ThrowAsync<AmazonS3Exception>();

        bigFails.Which.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        bigFails.Which.StatusCode.Should().Be(smallFails.Which.StatusCode);
        await multipartClient.Received(1).AbortMultipartUploadAsync(
            Arg.Is<AbortMultipartUploadRequest>(r => r.UploadId == "u1"), Arg.Any<CancellationToken>());
    }

    private static AmazonS3Exception Exists() =>
        new("At least one of the pre-conditions you specified did not hold")
        {
            StatusCode = HttpStatusCode.PreconditionFailed,
            ErrorCode = "PreconditionFailed",
        };
}
