using System.Globalization;
using System.Text;

namespace redb.Route.Serialization;

/// <summary>
/// The text of a body for an error message, such as the reply of a failed HTTP call. A text body (a <c>text/*</c>,
/// JSON, XML or form content type) is decoded with the charset of its content type and cut after
/// <see cref="MaxLength"/> characters; a binary body gives only its size;
/// a stream is not read, since reading it would take it from the step that consumes it. Secrets in the text are masked
/// here, before the cut, by the mask the caller gives (the endpoint's <c>MaskedBody</c>), so a logger that writes the
/// exception itself does not show them.
/// </summary>
internal static class ErrorBodyText
{
    /// <summary>Characters of the text before it is cut.</summary>
    private const int MaxLength = 1000;

    /// <summary>Written after a text cut at <see cref="MaxLength"/>.</summary>
    private const string CutMark = "...(cut)";

    /// <summary>Written for a body that is a stream.</summary>
    internal const string StreamNotRead = "response body is a stream, not read";

    /// <summary>
    /// Characters of the body that are decoded and masked; the rest of a large body is not looked at. More than the
    /// message shows, since a long secret shrinks to the mask and leaves room for what follows it.
    /// </summary>
    private const int ReadLimit = 4 * MaxLength;

    /// <summary>
    /// The text of <paramref name="body"/> whose content type is <paramref name="contentType"/>; empty for <c>null</c>.
    /// <paramref name="mask"/> takes the text and whether it is the whole body.
    /// </summary>
    internal static string Of(object? body, string? contentType, Func<string, bool, string> mask)
    {
        switch (body)
        {
            case null:
                return string.Empty;
            case Stream:
                return StreamNotRead;
            case byte[] bytes when !IsText(contentType):
                return $"{bytes.Length} bytes";
            case byte[] bytes:
                var start = Decoded(bytes, ContentTypeCharset.EncodingOf(contentType), out var isWhole);
                return Masked(start, isWhole, mask);
            default:
                var text = Convert.ToString(body, CultureInfo.InvariantCulture) ?? string.Empty;
                return text.Length > ReadLimit ? Masked(text[..ReadLimit], isWhole: false, mask) : Masked(text, isWhole: true, mask);
        }
    }

    /// <summary>The first <see cref="ReadLimit"/> characters of the body.</summary>
    private static string Decoded(byte[] bytes, Encoding encoding, out bool isWhole)
    {
        var characters = new char[ReadLimit];
        encoding.GetDecoder().Convert(bytes, characters, flush: true, out _, out var used, out isWhole);
        return new string(characters, 0, used);
    }

    /// <summary>The text masked, then cut at the limit: the cut never splits a secret, it is gone by then.</summary>
    private static string Masked(string text, bool isWhole, Func<string, bool, string> mask)
    {
        var masked = mask(text, isWhole);
        if (masked.Length > MaxLength)
            return masked[..MaxLength] + CutMark;
        return isWhole ? masked : masked + CutMark;
    }

    /// <summary>A content type whose body is text: <c>text/*</c>, JSON, XML (also <c>+json</c>, <c>+xml</c>) or a form.</summary>
    private static bool IsText(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return false;
        var semicolon = contentType.IndexOf(';');
        var media = (semicolon < 0 ? contentType : contentType[..semicolon]).Trim();
        return media.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || media.EndsWith("/json", StringComparison.OrdinalIgnoreCase)
            || media.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || media.EndsWith("/xml", StringComparison.OrdinalIgnoreCase)
            || media.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)
            || media.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
    }
}
