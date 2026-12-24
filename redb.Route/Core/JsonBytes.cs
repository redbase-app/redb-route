using System.Text;

namespace redb.Route.Core;

/// <summary>
/// The bytes of a JSON body as UTF-8, the form the System.Text.Json readers take: UTF-8 as it is, its byte order mark
/// dropped, UTF-16 and UTF-32 recognised by their byte order mark (RFC 8259 asks for UTF-8; a byte order mark is the
/// only sign of another encoding a reader may go by).
/// </summary>
internal static class JsonBytes
{
    private static readonly UTF32Encoding Utf32Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
    private static readonly UTF32Encoding Utf32Be = new(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);
    private static readonly UnicodeEncoding Utf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding Utf16Be = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    /// <summary>The JSON in <paramref name="bytes"/> as UTF-8 without a byte order mark.</summary>
    public static ReadOnlyMemory<byte> Utf8(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        // UTF-32 LE first: its mark begins with the UTF-16 LE one.
        if (span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
            return Encoding.UTF8.GetBytes(Utf32Le.GetString(bytes, 4, bytes.Length - 4));
        if (span.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
            return Encoding.UTF8.GetBytes(Utf32Be.GetString(bytes, 4, bytes.Length - 4));
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return bytes.AsMemory(3);
        if (span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return Encoding.UTF8.GetBytes(Utf16Le.GetString(bytes, 2, bytes.Length - 2));
        if (span.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return Encoding.UTF8.GetBytes(Utf16Be.GetString(bytes, 2, bytes.Length - 2));
        return bytes;
    }

    /// <summary>
    /// The rest of a stream that can seek, as UTF-8 JSON; the stream is left where it was, so a later step reads the same
    /// document. A stream that cannot seek reaches a step as its bytes (<see cref="ForwardOnlyBody"/>).
    /// </summary>
    public static ReadOnlyMemory<byte> Utf8(Stream stream)
    {
        var position = stream.Position;
        try
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return Utf8(copy.ToArray());
        }
        finally
        {
            stream.Position = position;
        }
    }
}
