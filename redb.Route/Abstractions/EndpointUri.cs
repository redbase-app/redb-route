using System.Text;
using System.Text.RegularExpressions;

namespace redb.Route.Abstractions;

/// <summary>
/// Parsed endpoint URI. Immutable record with normalized cache key.
/// Created by EndpointUriParser — the single URI parser for the entire framework.
/// </summary>
/// <param name="Scheme">URI scheme (e.g., "kafka", "rabbitmq", "redis", "direct").</param>
/// <param name="Path">Path part (e.g., "orders", "GET:user:123", "my-topic").</param>
/// <param name="NormalizedKey">Cache key: "{scheme}://{path}" without query parameters.</param>
/// <param name="RawParameters">Query string parameters as raw strings before type conversion.</param>
public sealed record EndpointUri(
    string Scheme,
    string Path,
    string NormalizedKey,
    IReadOnlyDictionary<string, string> RawParameters)
{
    /// <summary>Constant emitted in place of a redacted secret value.</summary>
    public const string Redacted = "****";

    /// <summary>
    /// Cache key without query parameters: scheme://path.
    /// Used by in-process transports (Direct, SEDA) where consumer and producer
    /// must share the same endpoint regardless of per-side options.
    /// </summary>
    public string BaseKey => $"{Scheme}://{Path}";

    /// <inheritdoc />
    public override string ToString() => ToMaskedUriString();

    // One masked key per instance, built on first use: a span of every message reads it. Held outside the record, so it
    // takes no part in equality and a copy made with 'with' builds its own. The key is kept with the generation of the
    // sensitive set it was built from: the [Sensitive] harvest of an options type runs at its first bind, so a key read
    // before that is built again after it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EndpointUri, MaskedKeyEntry> MaskedKeys = new();

    private sealed record MaskedKeyEntry(int Generation, string Text);

    /// <summary>
    /// <see cref="NormalizedKey"/> with its secrets masked, for log lines, span tags and error texts; never a lookup key
    /// (use <see cref="NormalizedKey"/> for that). The form is the one <see cref="Sanitize"/> gives for
    /// <see cref="NormalizedKey"/> (<c>scheme://path?key=value</c>, the keys in the same order), but the values are masked
    /// one parameter at a time, as parsed: a secret holding <c>&amp;</c> or <c>=</c> is masked whole, where the joined
    /// key would split it and show the part after the split.
    /// </summary>
    public string MaskedKey
    {
        get
        {
            var generation = Volatile.Read(ref _sensitiveGeneration);
            if (MaskedKeys.TryGetValue(this, out var kept) && kept.Generation == generation)
                return kept.Text;

            var built = new MaskedKeyEntry(generation, BuildMaskedKey());
            MaskedKeys.AddOrUpdate(this, built);
            return built.Text;
        }
    }

    private string BuildMaskedKey()
    {
        if (RawParameters.Count == 0)
            return Sanitize(NormalizedKey);

        var query = NormalizedKey.IndexOf('?');
        var sb = new StringBuilder(Sanitize(query >= 0 ? NormalizedKey[..query] : NormalizedKey));
        var sep = '?';
        foreach (var (key, value) in RawParameters.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(sep).Append(key).Append('=').Append(MaskValue(key, value));
            sep = '&';
        }

        return sb.ToString();
    }

    /// <summary>
    /// Reconstructs the full URI string including scheme, path, and all query parameters.
    /// Example: <c>seda:order-queue?concurrentConsumers=4&amp;size=1000</c>
    /// </summary>
    public string ToUriString()
    {
        if (RawParameters.Count == 0)
            return $"{Scheme}:{Path}";

        var sb = new StringBuilder();
        sb.Append(Scheme);
        sb.Append(':');
        sb.Append(Path);

        var sep = '?';
        foreach (var (key, value) in RawParameters)
        {
            sb.Append(sep);
            sb.Append(Uri.EscapeDataString(key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(value));
            sep = '&';
        }

        return sb.ToString();
    }

    // --- Secret detection ------------------------------------------------

    // Substring keywords (case-insensitive). A parameter name is treated as a
    // secret if it CONTAINS any of these. Deliberately avoids bare "key"/"pass"
    // so benign params (routingKey, partitionKey, ...) are never over-masked;
    // "password" already covers bindPassword/sslKeyPassword/proxyPassword/etc.
    private static readonly string[] SensitiveKeywords =
    {
        "password", "passphrase", "pwd", "secret", "token", "apikey",
        "accesskey", "credential", "connectionstring", "privatekey",
        "authorization", "bearer", "sasljaasconfig"
    };

    // Connector-registered extra names (copy-on-write; read via a stable snapshot).
    private static volatile HashSet<string> _extraSensitiveKeys =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Registers additional query-parameter names that must be masked in logs and
    /// telemetry (analogous to Camel's <c>addSanitizeKeywords</c>). Case-insensitive.
    /// Intended to be called once at startup by connector registration.
    /// </summary>
    public static void AddSensitiveKeys(params string[] keys)
    {
        if (keys is null || keys.Length == 0) return;
        var copy = new HashSet<string>(_extraSensitiveKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys)
            if (!string.IsNullOrWhiteSpace(k))
                copy.Add(k.Trim());
        _extraSensitiveKeys = copy;
        Interlocked.Increment(ref _sensitiveGeneration);
    }

    // Bumped by every AddSensitiveKeys, so a MaskedKey built from an older set is built again.
    private static int _sensitiveGeneration;

    /// <summary>Returns <c>true</c> if a query-parameter name should be masked.</summary>
    public static bool IsSensitiveKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        if (_extraSensitiveKeys.Contains(key)) return true;
        foreach (var kw in SensitiveKeywords)
            if (key.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // Masks the password segment of a "user:password@host..." authority/path.
    // Anchored at start so only the leading userinfo (authority position) matches, after any leading slashes: the path of
    // "http:/user:password@host" or "http:///user:password@host" holds them, and the connector still reads it as an
    // address. A bare "host:port/seg@x" (no ':' before '@' within the authority) is left as-is.
    private static readonly Regex PathUserInfoPassword =
        new(@"^(/*[^/@:]*:)([^/@]*)@", RegexOptions.Compiled);

    /// <summary>
    /// Masks the password in userinfo of a scheme-less path/authority
    /// (<c>user:password@host</c> → <c>user:****@host</c>). Returns the input
    /// unchanged when there is no userinfo password.
    /// </summary>
    public static string MaskUserInfoPassword(string pathOrAuthority)
    {
        if (string.IsNullOrEmpty(pathOrAuthority) || pathOrAuthority.IndexOf('@') < 0)
            return pathOrAuthority;
        return PathUserInfoPassword.Replace(pathOrAuthority, m => m.Groups[1].Value + Redacted + "@");
    }

    /// <summary>
    /// Format-preserving redaction of a raw endpoint URI string. Keeps scheme,
    /// separator (<c>://</c> vs <c>:</c>), path, parameter names, order, and every
    /// non-secret value byte-for-byte; replaces sensitive query-parameter values and
    /// the userinfo password with <see cref="Redacted"/>. Never throws.
    /// Use this at every logging / telemetry / DTO boundary that would otherwise emit
    /// a raw URI (Camel <c>URISupport.sanitizeUri</c> equivalent).
    /// </summary>
    public static string Sanitize(string? rawUri)
    {
        if (string.IsNullOrEmpty(rawUri)) return rawUri ?? string.Empty;

        var queryIndex = rawUri.IndexOf('?');
        var basePart = queryIndex >= 0 ? rawUri[..queryIndex] : rawUri;
        var queryPart = queryIndex >= 0 ? rawUri[(queryIndex + 1)..] : null;

        // Mask userinfo password in the authority (only for scheme://authority form).
        var doubleSlash = basePart.IndexOf("://", StringComparison.Ordinal);
        if (doubleSlash > 0)
        {
            var head = basePart[..(doubleSlash + 3)];
            var rest = basePart[(doubleSlash + 3)..];
            basePart = head + MaskUserInfoPassword(rest);
        }

        if (queryPart is null)
            return basePart;

        var pairs = queryPart.Split('&');
        for (var i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var rawKey = pair[..eq];
            // Key may be URL-encoded; decode only for the sensitivity test.
            var key = Uri.UnescapeDataString(rawKey);
            if (IsSensitiveKey(key))
            {
                pairs[i] = rawKey + "=" + Redacted;
                continue;
            }

            // An address in the value (nodes=http://user:password@host) keeps its user and loses the password, as in
            // ToMaskedUriString. An escaped value is decoded to find it and then shown decoded.
            var rawValue = pair[(eq + 1)..];
            var masked = RedactUserInfoPasswords(rawValue);
            if (masked == rawValue)
            {
                if (rawValue.IndexOf('%') < 0)
                    continue;
                var decoded = Uri.UnescapeDataString(rawValue);
                masked = RedactUserInfoPasswords(decoded);
                if (masked == decoded)
                    continue;
                masked = EscapeShown(masked);
            }

            pairs[i] = rawKey + "=" + masked;
        }

        return basePart + "?" + string.Join("&", pairs);
    }

    /// <summary>The length up to which <see cref="ForLog"/> keeps a URI whole.</summary>
    public const int LogLength = 120;

    /// <summary>
    /// The short log form of a raw endpoint URI: <see cref="Sanitize"/>d, and when longer than <see cref="LogLength"/>,
    /// cut at the last parameter boundary (<c>?</c> or <c>&amp;</c>) that keeps at least half of it, or else at the length,
    /// never inside a <see cref="Redacted"/> value, followed by <c>... [+N chars #hash]</c>. The hash is the first eight
    /// hex digits of the SHA-256 of the whole sanitized URI, so two endpoints that share a long prefix still read apart.
    /// </summary>
    public static string ForLog(string? rawUri)
    {
        var full = Sanitize(rawUri);
        if (full.Length <= LogLength) return full;

        var cut = full.LastIndexOfAny(['?', '&'], LogLength);
        if (cut < LogLength / 2) cut = LogLength;
        // A cut inside a masked value would show part of the mask, as if the secret were cut: keep the mask whole.
        for (var start = full.IndexOf(Redacted, StringComparison.Ordinal); start >= 0 && start < cut;
             start = full.IndexOf(Redacted, start + 1, StringComparison.Ordinal))
        {
            if (start + Redacted.Length > cut)
            {
                cut = start + Redacted.Length;
                break;
            }
        }

        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..8].ToLowerInvariant();
        return $"{full[..cut]}... [+{full.Length - cut} chars #{hash}]";
    }

    /// <summary>
    /// An endpoint URI or name for an Information line of <paramref name="logger"/>: the short form of
    /// <see cref="ForLog(string?)"/>, or the whole <see cref="Sanitize"/>d URI on the same line when the logger has Debug
    /// on. Start and stop lines of the engine and the connectors use it.
    /// </summary>
    public static string ForLog(string? rawUri, Microsoft.Extensions.Logging.ILogger? logger) =>
        logger?.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug) == true ? Sanitize(rawUri) : ForLog(rawUri);

    /// <summary>
    /// Redacts <c>key=value</c> (also quoted) and JSON <c>"key": value</c> secrets inside arbitrary text — connection
    /// strings (<c>...;Password=p;...</c>), query fragments, and driver exception messages that may embed any of them.
    /// Only the value of a key considered sensitive by <see cref="IsSensitiveKey"/> is replaced, and the password of a URI
    /// quoted in the text (<c>amqp://user:password@host</c>); everything else is preserved verbatim. Never throws.
    /// <para>
    /// Use this as the backstop for text that is not a parseable endpoint URI. Note that logging an
    /// <see cref="Exception"/> object itself cannot be scrubbed in-process (the formatter renders
    /// <c>ToString()</c>); wire this into a logging-sink filter for that case.
    /// </para>
    /// </summary>
    public static string RedactSecrets(string? text) => Redact(text, xmlElements: false);

    /// <summary>
    /// <see cref="RedactSecrets"/> for the text of a message body, which also masks the XML elements with a secret name.
    /// Only a body is read as XML: in the message of an exception <c>IOptions&lt;TokenOptions&gt;</c> is a type, not an
    /// element. <paramref name="isWhole"/> is <c>false</c> for the first part of a longer body. A value the cut splits is
    /// masked to the end there already; an address the cut splits before its <c>@</c> does not show that it holds a
    /// password, so what stands after its <c>://</c> is dropped.
    /// </summary>
    internal static string RedactBody(string text, bool isWhole)
    {
        if (!isWhole)
        {
            var last = -1;
            for (var start = NextAuthority(text, 0); start >= 0; start = NextAuthority(text, start))
                last = start;
            var end = last;
            while (end >= 0 && end < text.Length && !IsAuthorityEnd(text, end))
                end++;
            if (last >= 0 && end == text.Length)
                text = text[..last];
        }
        return Redact(text, xmlElements: true);
    }

    // The elements go before the assignments: an unquoted value may run over a tag (token=a<password>) and hide it.
    private static string Redact(string? text, bool xmlElements)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // A URI quoted in the text may carry a password in its userinfo (amqp://user:password@host).
        text = RedactUserInfoPasswords(text);
        text = RedactJsonPairs(text);
        if (xmlElements)
            text = RedactXmlElements(text);
        if (text.IndexOf('=') < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        var i = 0;

        while (i < text.Length)
        {
            var eq = text.IndexOf('=', i);
            if (eq < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            if (TryQuotedSecret(text, i, eq, out var quotedStart, out var quotedEnd))
            {
                sb.Append(text, i, quotedStart - i).Append(Redacted);
                i = quotedEnd;
                continue;
            }

            // The key is the run of identifier-ish characters immediately before '='.
            var keyStart = eq;
            while (keyStart > i && IsKeyChar(text[keyStart - 1]))
                keyStart--;
            var key = text[keyStart..eq];

            // The value runs to the next separator (connection-string ';', query '&', quote, space).
            var valueStart = eq + 1;
            var valueEnd = valueStart;
            while (valueEnd < text.Length && !IsValueDelimiter(text[valueEnd]))
                valueEnd++;

            sb.Append(text, i, eq - i + 1);          // everything up to and including '='

            if (valueEnd > valueStart && key.Length > 0 && IsSensitiveKey(key))
                sb.Append(Redacted);
            else
                sb.Append(text, valueStart, valueEnd - valueStart);

            i = valueEnd;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Whether the assignment at <paramref name="eq"/> gives a secret name a value in quotes (<c>password="a b"</c>,
    /// <c>password='a b'</c>, an XML attribute), blanks around the <c>=</c> allowed. The content runs to the closing
    /// quote as in JSON, also where the quotes themselves are escaped; a doubled quote (<c>"a""b"</c>, a connection string)
    /// belongs to it. Without a closing quote it runs to the end of the text.
    /// </summary>
    private static bool TryQuotedSecret(string text, int from, int eq, out int start, out int end)
    {
        start = end = eq + 1;
        var open = eq + 1;
        while (open < text.Length && char.IsWhiteSpace(text[open]))
            open++;
        var level = 0;
        while (open < text.Length && text[open] == '\\')
        {
            open++;
            level++;
        }
        if (open >= text.Length || text[open] is not ('"' or '\''))
            return false;

        var keyEnd = eq;
        while (keyEnd > from && char.IsWhiteSpace(text[keyEnd - 1]))
            keyEnd--;
        var keyStart = keyEnd;
        while (keyStart > from && IsKeyChar(text[keyStart - 1]))
            keyStart--;
        if (!IsSensitiveKey(text[keyStart..keyEnd]))
            return false;

        var quote = text[open];
        start = open + 1;
        var close = QuotedEnd(text, start, level, quote);
        while (level == 0 && close >= 0 && close + 1 < text.Length && text[close + 1] == quote)
            close = QuotedEnd(text, close + 2, level, quote);
        end = close < 0 ? text.Length : close - level;
        return end > start;
    }

    /// <summary>
    /// Masks the value of every JSON pair <c>"key": value</c> in <paramref name="text"/> whose key is a secret by
    /// <see cref="IsSensitiveKey"/>, at any depth, also inside JSON that a string of the text holds escaped
    /// (<c>{\"token\":\"...\"}</c>). A string loses what stands between its quotes; a number, a literal, an object or an
    /// array is replaced whole. Where the value has no proper end (the text is cut, the JSON is broken), everything up to
    /// the end of the text is masked: more, not less.
    /// </summary>
    private static string RedactJsonPairs(string text)
    {
        StringBuilder? sb = null;
        var copied = 0;
        var colon = text.IndexOf(':');
        while (colon >= 0)
        {
            var next = colon + 1;
            if (IsAfterSensitiveJsonKey(text, colon, out var level))
            {
                var (start, end) = JsonValueToMask(text, colon + 1, level);
                if (end > start)
                {
                    sb ??= new StringBuilder(text.Length);
                    sb.Append(text, copied, start - copied).Append(Redacted);
                    copied = next = end;
                }
            }
            colon = next < text.Length ? text.IndexOf(':', next) : -1;
        }
        return sb is null ? text : sb.Append(text, copied, text.Length - copied).ToString();
    }

    // Whether a quoted secret name stands before the colon, blanks allowed. A name is letters, digits, "_", "." and "-":
    // a quoted address or path before a colon (Get "https://host/token": refused) is the text of a message. level: the
    // backslashes before its quotes, 0 in plain JSON, 1 in JSON escaped once into a string, 3 in JSON escaped twice.
    private static bool IsAfterSensitiveJsonKey(string text, int colon, out int level)
    {
        level = 0;
        var quote = colon - 1;
        while (quote >= 0 && char.IsWhiteSpace(text[quote]))
            quote--;
        if (quote <= 0 || text[quote] != '"')
            return false;

        var keyEnd = quote;
        while (keyEnd > 0 && text[keyEnd - 1] == '\\')
            keyEnd--;
        level = quote - keyEnd;
        var open = keyEnd > 0 ? text.LastIndexOf('"', keyEnd - 1) : -1;
        if (open < 0)
            return false;
        var key = text[(open + 1)..keyEnd];
        return key.All(IsKeyChar) && IsSensitiveKey(key);
    }

    // The part of the value after a secret key that the mask replaces; empty for an empty string or no value.
    private static (int Start, int End) JsonValueToMask(string text, int from, int level)
    {
        var start = from;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
            start++;
        if (start == text.Length)
            return (start, start);

        if (text[start] is '{' or '[')
            return (start, JsonStructureEnd(text, start, level));

        var quote = start;
        while (quote < text.Length && text[quote] == '\\')
            quote++;
        if (quote < text.Length && text[quote] == '"')
        {
            var close = QuotedEnd(text, quote + 1, quote - start, '"');
            return (quote + 1, close < 0 ? text.Length : close - (quote - start));
        }

        // A number or a literal, or the mask itself in a text masked before; anything else is not JSON.
        var end = start;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '+' or '-' or '.' or '*'))
            end++;
        var after = end;
        while (after < text.Length && char.IsWhiteSpace(text[after]))
            after++;
        return after == text.Length || text[after] is ',' or '}' or ']' ? (start, end) : (start, text.Length);
    }

    // The quote that closes a quoted value whose quotes have level backslashes before them; -1 when there is none.
    // An escaped quote of the value has more backslashes, and an escaped backslash before the closing quote adds whole
    // groups of 2 * (level + 1). Fewer backslashes close the string around it: this one was cut.
    private static int QuotedEnd(string text, int from, int level, char quote)
    {
        var backslashes = 0;
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                backslashes++;
                continue;
            }
            if (text[i] == quote)
            {
                if (backslashes < level)
                    return -1;
                if (backslashes % (2 * (level + 1)) == level)
                    return i;
            }
            backslashes = 0;
        }
        return -1;
    }

    // The position after the bracket that closes the object or the array at start; the end of the text when none does.
    private static int JsonStructureEnd(string text, int start, int level)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '{' or '[':
                    depth++;
                    break;
                case '}' or ']':
                    if (--depth == 0)
                        return i + 1;
                    break;
                case '"':
                    i = QuotedEnd(text, i + 1, level, '"');
                    if (i < 0)
                        return text.Length;
                    break;
            }
        }
        return text.Length;
    }

    /// <summary>
    /// Masks the content of every XML element in <paramref name="text"/> whose local name is a secret by
    /// <see cref="IsSensitiveKey"/>: the elements, CDATA sections and comments inside it go with it. Where the element has
    /// no proper end (the text is cut, the XML is broken), everything up to the end of the text is masked.
    /// </summary>
    private static string RedactXmlElements(string text)
    {
        StringBuilder? sb = null;
        var copied = 0;
        var tag = text.IndexOf('<');
        while (tag >= 0)
        {
            var next = tag + 1;
            var nameEnd = XmlNameEnd(text, next);
            if (nameEnd > next && IsSensitiveKey(LocalName(text[next..nameEnd])))
            {
                var start = XmlTagEnd(text, nameEnd, out var isEmpty);
                var (from, end) = start < 0 ? (nameEnd, text.Length)
                    : isEmpty ? (start, start)
                    : (start, XmlContentEnd(text, start, text.AsSpan(next, nameEnd - next)));
                if (end > from)
                {
                    sb ??= new StringBuilder(text.Length);
                    sb.Append(text, copied, from - copied).Append(Redacted);
                    copied = end;
                }
                next = end;
            }
            tag = next < text.Length ? text.IndexOf('<', next) : -1;
        }
        return sb is null ? text : sb.Append(text, copied, text.Length - copied).ToString();
    }

    private static string LocalName(string name) => name[(name.LastIndexOf(':') + 1)..];

    // The end of the element name at from, or from when what stands there is not the name of a tag (a < b, Func<A, B>).
    private static int XmlNameEnd(string text, int from)
    {
        if (from >= text.Length || !(char.IsLetter(text[from]) || text[from] == '_'))
            return from;
        var end = from;
        while (end < text.Length && (IsKeyChar(text[end]) || text[end] == ':'))
            end++;
        return end < text.Length && (text[end] is '>' or '/' || char.IsWhiteSpace(text[end])) ? end : from;
    }

    // The position after the '>' of a tag, past the '>' inside its attribute values; -1 when the tag does not end.
    private static int XmlTagEnd(string text, int from, out bool isEmpty)
    {
        isEmpty = false;
        var quote = '\0';
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                isEmpty = text[i - 1] == '/';
                return i + 1;
            }
        }
        return -1;
    }

    // The start of the tag that closes the element whose content starts at from; the end of the text when none does.
    private static int XmlContentEnd(string text, int from, ReadOnlySpan<char> name)
    {
        var depth = 1;
        var i = text.IndexOf('<', from);
        while (i >= 0)
        {
            var rest = text.AsSpan(i + 1);
            var next = i + 1;
            if (rest.StartsWith("![CDATA[", StringComparison.Ordinal))
            {
                next = text.IndexOf("]]>", next, StringComparison.Ordinal);
            }
            else if (rest.StartsWith("!--", StringComparison.Ordinal))
            {
                next = text.IndexOf("-->", next, StringComparison.Ordinal);
            }
            else
            {
                // "<\/name>" is how JSON may write the closing tag inside a string.
                var slash = rest.StartsWith("\\/", StringComparison.Ordinal) ? 2 : rest.StartsWith("/", StringComparison.Ordinal) ? 1 : 0;
                var nameEnd = XmlNameEnd(text, next + slash);
                if (text.AsSpan(next + slash, nameEnd - next - slash).SequenceEqual(name))
                {
                    if (slash > 0)
                    {
                        if (--depth == 0)
                            return i;
                    }
                    else
                    {
                        next = XmlTagEnd(text, nameEnd, out var isEmpty);
                        if (!isEmpty)
                            depth++;
                    }
                }
            }
            if (next < 0)
                break;
            i = text.IndexOf('<', next);
        }
        return text.Length;
    }

    /// <summary>
    /// Masks the password of every <c>scheme://user:password@host</c> in <paramref name="text"/>: the authority after
    /// <c>://</c> runs to the next <c>/</c>, <c>?</c>, <c>#</c>, quote or white space, and its userinfo (before the last
    /// <c>@</c>) keeps the user and loses what follows the first <c>:</c>. A comma or a semicolon ends it only where the
    /// next address (<c>scheme://</c>) starts right after it, blanks allowed: a password may hold either, and so may a host
    /// list (<c>mongodb://u:p@a:1,b:2</c>). Where that cannot be told apart, more is masked, not less.
    /// </summary>
    private static string RedactUserInfoPasswords(string text)
    {
        var authorityStart = NextAuthority(text, 0);
        if (authorityStart < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (authorityStart >= 0)
        {
            var authorityEnd = authorityStart;
            while (authorityEnd < text.Length && !IsAuthorityEnd(text, authorityEnd))
                authorityEnd++;

            sb.Append(text, i, authorityStart - i);
            var at = text.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
            var colon = at > authorityStart ? text.IndexOf(':', authorityStart, at - authorityStart) : -1;
            if (colon >= 0)
            {
                sb.Append(text, authorityStart, colon - authorityStart + 1);
                sb.Append(Redacted);
                sb.Append(text, at, authorityEnd - at);
            }
            else
            {
                sb.Append(text, authorityStart, authorityEnd - authorityStart);
            }

            i = authorityEnd;
            authorityStart = NextAuthority(text, authorityEnd);
        }
        sb.Append(text, i, text.Length - i);
        return sb.ToString();
    }

    // The masked value of one parsed parameter, shared by ToMaskedUriString and MaskedKey: a secret by IsSensitiveKey is
    // masked whole, any other value has the password of a URI inside it masked.
    private static string MaskValue(string key, string value) =>
        IsSensitiveKey(key) ? Redacted : RedactUserInfoPasswords(value);

    // A value shown as written: only what would split the pair or change it when parsed back is escaped ('%' is
    // unescaped, '&' ends the pair), and a control character, which would break the line it is shown on.
    private static string EscapeShown(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '%' or '&' || char.IsControl(c))
                sb.Append(Uri.EscapeDataString(c.ToString()));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    // The position after the next "://" from an index, also as JSON may write it inside a string (":\/\/"); -1 for none.
    private static int NextAuthority(string text, int from)
    {
        for (var colon = text.IndexOf(':', from); colon >= 0; colon = text.IndexOf(':', colon + 1))
        {
            if (AuthorityAfter(text, colon) is var start and >= 0)
                return start;
        }
        return -1;
    }

    // The position after "://" or ":\/\/" when it stands at the colon, -1 when it does not.
    private static int AuthorityAfter(string text, int colon)
    {
        var i = colon + 1;
        for (var slashes = 0; slashes < 2; slashes++)
        {
            while (i < text.Length && text[i] == '\\')
                i++;
            if (i >= text.Length || text[i] != '/')
                return -1;
            i++;
        }
        return i;
    }

    private static bool IsAuthorityEnd(string text, int index) => text[index] switch
    {
        '/' or '?' or '#' or '"' or '\'' => true,
        ',' or ';' => NextAddressStarts(text, index + 1),
        var c => char.IsWhiteSpace(c),
    };

    // Whether an address (scheme://) starts at index, after blanks.
    private static bool NextAddressStarts(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        if (index >= text.Length || !char.IsAsciiLetter(text[index]))
            return false;
        while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] is '+' or '-' or '.'))
            index++;
        return index < text.Length && text[index] == ':' && AuthorityAfter(text, index) >= 0;
    }

    private static bool IsKeyChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '-';

    private static bool IsValueDelimiter(char c) =>
        c is ';' or '&' or '"' or '\'' || char.IsWhiteSpace(c);

    /// <summary>
    /// Reconstructs the URI with sensitive parameters and userinfo passwords masked.
    /// Secret values are fully redacted to <see cref="Redacted"/> (no partial disclosure).
    /// Example: <c>rabbitmq:my-queue?host=localhost&amp;username=admin&amp;password=****</c>
    /// </summary>
    public string ToMaskedUriString()
    {
        var maskedPath = MaskUserInfoPassword(Path);

        if (RawParameters.Count == 0)
            return $"{Scheme}:{maskedPath}";

        var sb = new StringBuilder();
        sb.Append(Scheme);
        sb.Append(':');
        sb.Append(maskedPath);

        var sep = '?';
        foreach (var (key, value) in RawParameters)
        {
            sb.Append(sep);
            sb.Append(Uri.EscapeDataString(key));
            sb.Append('=');
            if (IsSensitiveKey(key))
                sb.Append(Redacted);
            else
            {
                // The password of an address in the value is masked, and the value is then shown as written.
                var masked = MaskValue(key, value);
                sb.Append(masked == value ? Uri.EscapeDataString(value) : EscapeShown(masked));
            }
            sep = '&';
        }

        return sb.ToString();
    }
}
