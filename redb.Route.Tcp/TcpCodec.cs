using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace redb.Route.Tcp;

/// <summary>
/// Codec for reading and writing framed TCP messages.
/// Supports Raw, TextLine, and LengthPrefixed framing modes.
/// Stateless; a TextLine connection keeps its read-ahead in a <see cref="TcpLineReader"/> of its own.
/// </summary>
internal static class TcpCodec
{
    /// <summary>
    /// Reads one framed message from the stream.
    /// Returns null if the connection is closed (0 bytes read).
    /// </summary>
    public static Task<byte[]?> ReadMessageAsync(
        Stream stream, TcpFraming framing, string delimiter, int bufferSize, CancellationToken ct)
        => ReadMessageAsync(stream, framing, delimiter, bufferSize, TcpEndpointOptions.DefaultMaxFrameSize, ct);

    /// <summary>
    /// Reads one framed message from the stream, a LengthPrefixed frame bounded by <paramref name="maxFrameSize"/>
    /// (0: no limit). Returns null if the connection is closed (0 bytes read).
    /// </summary>
    /// <exception cref="TcpFrameLimitException">The frame's header names more than <paramref name="maxFrameSize"/>.</exception>
    public static async Task<byte[]?> ReadMessageAsync(
        Stream stream, TcpFraming framing, string delimiter, int bufferSize, int maxFrameSize, CancellationToken ct)
    {
        return framing switch
        {
            // One byte at a time: a call without a reader of its own must not read past the delimiter.
            TcpFraming.TextLine => await new TcpLineReader(stream, Encoding.UTF8.GetBytes(delimiter), 1,
                TcpEndpointOptions.DefaultMaxLineLength).ReadAsync(ct).ConfigureAwait(false),
            TcpFraming.LengthPrefixed => await ReadLengthPrefixedAsync(stream, maxFrameSize, ct).ConfigureAwait(false),
            _ => await ReadRawAsync(stream, bufferSize, ct).ConfigureAwait(false)
        };
    }

    /// <summary>The line reader of a new connection when the endpoint reads TextLine; null for the other framings.</summary>
    public static TcpLineReader? LineReaderFor(Stream stream, TcpEndpointOptions options)
        => options.Framing == TcpFraming.TextLine
            ? new TcpLineReader(stream, Encoding.UTF8.GetBytes(options.Delimiter), options.ReadChunkSize, options.MaxLineLength)
            : null;

    /// <summary>
    /// Reads one message of a connection: through its <paramref name="lines"/> reader for TextLine, else framed by
    /// the endpoint's options.
    /// </summary>
    public static Task<byte[]?> ReadMessageAsync(Stream stream, TcpLineReader? lines, TcpEndpointOptions options,
        CancellationToken ct)
        => lines is not null
            ? lines.ReadAsync(ct)
            : ReadMessageAsync(stream, options.Framing, options.Delimiter, options.ReadChunkSize, options.MaxFrameSize, ct);

    /// <summary>
    /// Writes one framed message to the stream.
    /// </summary>
    public static async Task WriteMessageAsync(
        Stream stream, byte[] data, TcpFraming framing, string delimiter, Encoding encoding, CancellationToken ct)
    {
        switch (framing)
        {
            case TcpFraming.TextLine:
                await stream.WriteAsync(data, ct).ConfigureAwait(false);
                var delimBytes = encoding.GetBytes(delimiter);
                await stream.WriteAsync(delimBytes, ct).ConfigureAwait(false);
                break;

            case TcpFraming.LengthPrefixed:
                var header = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
                await stream.WriteAsync(header, ct).ConfigureAwait(false);
                await stream.WriteAsync(data, ct).ConfigureAwait(false);
                break;

            default: // Raw
                await stream.WriteAsync(data, ct).ConfigureAwait(false);
                break;
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The first buffer of a LengthPrefixed frame; it doubles as the bytes arrive, up to the frame's length.</summary>
    private const int FirstFrameBuffer = 64 * 1024;

    /// <summary>
    /// Reads a 4-byte big-endian length header, then exactly that many bytes. The header is checked against
    /// <paramref name="maxFrameSize"/> before anything is read, and the buffer grows with the bytes that arrive, so a
    /// header alone costs no memory for the length it names.
    /// </summary>
    private static async Task<byte[]?> ReadLengthPrefixedAsync(Stream stream, int maxFrameSize, CancellationToken ct)
    {
        var header = new byte[4];
        var headerRead = await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        if (!headerRead) return null;

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0) return [];
        if (maxFrameSize > 0 && length > maxFrameSize)
            throw new TcpFrameLimitException(
                $"A LengthPrefixed frame of {length} bytes is over maxFrameSize ({maxFrameSize} bytes); the connection " +
                "is closed. Raise maxFrameSize, or set it to 0 for no limit, if frames this large are expected.");

        var payload = new byte[Math.Min(length, FirstFrameBuffer)];
        var offset = 0;
        while (offset < length)
        {
            if (offset == payload.Length)
                Array.Resize(ref payload, (int)Math.Min(length, 2L * payload.Length));
            var read = await stream.ReadAsync(payload.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0) return null;
            offset += read;
        }

        return payload;
    }

    /// <summary>Reads a single chunk of available data (raw mode).</summary>
    private static async Task<byte[]?> ReadRawAsync(Stream stream, int bufferSize, CancellationToken ct)
    {
        var buffer = new byte[bufferSize];
        var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
        if (read == 0) return null;

        return buffer.AsSpan(0, read).ToArray();
    }

    /// <summary>Reads exactly buffer.Length bytes or returns false on EOF.</summary>
    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }
}

/// <summary>
/// The TextLine reader of one connection. It reads the stream in chunks and keeps what follows a delimiter for the next
/// line, so one connection needs one reader for its whole life. A line longer than <c>maxLineLength</c> (0: no limit)
/// throws <see cref="TcpFrameLimitException"/> once that many bytes came without a delimiter.
/// </summary>
internal sealed class TcpLineReader
{
    private readonly Stream _stream;
    private readonly byte[] _delimiter;
    private readonly int _chunkSize;
    private readonly int _maxLineLength;
    private byte[] _buffer;
    private int _start;
    private int _end;

    public TcpLineReader(Stream stream, byte[] delimiter, int chunkSize, int maxLineLength)
    {
        if (delimiter.Length == 0)
            throw new ArgumentException("The TextLine delimiter is empty.", nameof(delimiter));
        _stream = stream;
        _delimiter = delimiter;
        _chunkSize = Math.Max(1, chunkSize);
        _maxLineLength = maxLineLength;
        _buffer = new byte[Math.Max(_chunkSize, delimiter.Length)];
    }

    /// <summary>The next line without its delimiter; the rest of the stream at its end; null when nothing is left.</summary>
    public async Task<byte[]?> ReadAsync(CancellationToken ct)
    {
        var searched = 0; // bytes after _start known to hold no delimiter start
        while (true)
        {
            // A full search of the bytes held: a delimiter whose start repeats inside it ("aab" in "aaab") is found too.
            var scanFrom = _start + searched;
            var at = _buffer.AsSpan(scanFrom, _end - scanFrom).IndexOf(_delimiter);
            if (at >= 0)
            {
                var lineEnd = scanFrom + at;
                CheckLength(lineEnd - _start);
                var line = _buffer.AsSpan(_start, lineEnd - _start).ToArray();
                _start = lineEnd + _delimiter.Length;
                return line;
            }

            CheckLength(_end - _start - (_delimiter.Length - 1));
            // The part of a delimiter may already be held: the next search starts where it could begin.
            searched = Math.Max(0, _end - _start - (_delimiter.Length - 1));

            MakeRoom();
            var read = await _stream.ReadAsync(_buffer.AsMemory(_end, Math.Min(_chunkSize, _buffer.Length - _end)), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                if (_end == _start) return null;
                var rest = _buffer.AsSpan(_start, _end - _start).ToArray();
                _start = _end;
                return rest;
            }
            _end += read;
        }
    }

    private void CheckLength(int length)
    {
        if (_maxLineLength > 0 && length > _maxLineLength)
            throw new TcpFrameLimitException(
                $"A TextLine line is over maxLineLength ({_maxLineLength} bytes) without its delimiter; the connection " +
                "is closed. Raise maxLineLength, or set it to 0 for no limit, if lines this long are expected.");
    }

    /// <summary>Moves the held bytes to the front, and grows the buffer when they fill it.</summary>
    private void MakeRoom()
    {
        if (_start > 0)
        {
            var held = _end - _start;
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, held);
            _start = 0;
            _end = held;
        }
        if (_end + _chunkSize > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _end + _chunkSize));
    }
}

/// <summary>
/// A frame over the endpoint's limit. The stream cannot be read on past it, so the connection that carried it is
/// closed.
/// </summary>
public sealed class TcpFrameLimitException(string message) : IOException(message);
