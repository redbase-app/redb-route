using System.Text;

namespace redb.Route.Serialization;

/// <summary>
/// The encoding a content type names with its <c>charset</c> parameter (<c>text/plain; charset=iso-8859-1</c>). UTF-8
/// when the content type is missing, has no charset, or names one this runtime does not know. The body conversion
/// (<c>ConvertBodyTo</c>) and the text of a body in an error message read text with it.
/// </summary>
internal static class ContentTypeCharset
{
    /// <summary>The encoding of <paramref name="contentType"/>; UTF-8 when it names none this runtime knows.</summary>
    internal static Encoding EncodingOf(string? contentType)
    {
        if (contentType is null)
            return Encoding.UTF8;

        // Parse charset from ContentType, e.g. "text/plain; charset=iso-8859-1"
        var charsetIndex = contentType.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (charsetIndex >= 0)
        {
            var charset = contentType[(charsetIndex + 8)..].Trim().TrimEnd(';').Trim();
            try
            {
                return Encoding.GetEncoding(charset);
            }
            catch
            {
                // Unknown charset — fall back to UTF-8
            }
        }

        return Encoding.UTF8;
    }
}
