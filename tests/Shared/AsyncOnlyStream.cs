using System.Text;

namespace redb.Route.Tests.Shared;

/// <summary>
/// A body stream as Kestrel's request body is by default: it reads forward only and refuses synchronous reads, so a
/// step that reads it must read it asynchronously.
/// </summary>
public sealed class AsyncOnlyStream(byte[] bytes) : Stream
{
    private const string Refusal = "Synchronous operations are disallowed. Call ReadAsync or set AllowSynchronousIO to true instead.";
    private readonly MemoryStream _inner = new(bytes);

    public AsyncOnlyStream(string text) : this(Encoding.UTF8.GetBytes(text)) { }

    public bool Disposed { get; private set; }

    public override bool CanRead => !Disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException(Refusal);
    public override int Read(Span<byte> buffer) => throw new InvalidOperationException(Refusal);
    public override void CopyTo(Stream destination, int bufferSize) => throw new InvalidOperationException(Refusal);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => _inner.ReadAsync(buffer, offset, count, cancellationToken);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => _inner.ReadAsync(buffer, cancellationToken);

    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        var buffer = new byte[bufferSize];
        int read;
        while ((read = await ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}
