using redb.Route.Abstractions;

namespace redb.Route.Core;

/// <summary>
/// The one place a step that only reads the body (an XSD check, XPath, JsonPath) takes a stream that cannot seek: an
/// HTTP request, an S3 object, a file read with <c>streamBody</c>. Read once, such a stream is spent, and a body left as
/// it would reach the next step empty (a file written with no content). The step reads it to its end, the bytes it read
/// become the body, and the source stream is closed, as <see cref="StreamCacheBody"/> closes the stream it replaces.
/// </summary>
/// <remarks>
/// The whole stream is held in memory. For a large streamed body put <c>.StreamCaching()</c> before the step: the cache
/// can seek, so the step reads it in place and restores its position.
/// </remarks>
internal static class ForwardOnlyBody
{
    /// <summary>
    /// <paramref name="value"/> unless it is a stream that cannot seek; then the bytes read from it. When that stream is
    /// the In body, the bytes replace it and the stream is closed; a stream from elsewhere (a header) is read but left to
    /// its owner.
    /// </summary>
    public static object? Readable(IExchange exchange, object? value)
    {
        if (value is not Stream stream || stream.CanSeek)
            return value;

        byte[] bytes;
        using (var copy = new MemoryStream())
        {
            stream.CopyTo(copy);
            bytes = copy.ToArray();
        }

        if (ReferenceEquals(exchange.In.Body, stream))
        {
            exchange.In.Body = bytes;
            stream.Dispose();
        }
        return bytes;
    }

    /// <summary>
    /// Reads an In body that is a stream that cannot seek asynchronously and makes its bytes the body; any other body is
    /// left as it is. Called by a step that runs asynchronously before it reads the body: some streams (Kestrel's
    /// request body) allow no synchronous reads.
    /// </summary>
    public static async Task BufferAsync(IExchange exchange, CancellationToken ct)
    {
        if (exchange.In.Body is not Stream stream || stream.CanSeek)
            return;

        byte[] bytes;
        using (var copy = new MemoryStream())
        {
            await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
            bytes = copy.ToArray();
        }

        exchange.In.Body = bytes;
        stream.Dispose();
    }
}
