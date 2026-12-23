namespace redb.Route.WebSocket;

/// <summary>
/// A WebSocket message over the endpoint's <c>maxMessageSize</c>. The connection that carried it is closed with status
/// 1009 (message too big).
/// </summary>
public sealed class WsMessageLimitException(string message) : Exception(message)
{
    /// <summary>The text of the exception and of the log line for a message over <paramref name="limit"/> bytes.</summary>
    internal static string Describe(int limit) =>
        $"A WebSocket message is over maxMessageSize ({limit} bytes); the connection is closed with 1009. Raise " +
        "maxMessageSize, or set it to 0 for no limit, if messages this large are expected.";

    /// <summary>Whether <paramref name="held"/> bytes and <paramref name="more"/> to come pass <paramref name="limit"/> (0: none).</summary>
    internal static bool Passes(long held, int more, int limit) => limit > 0 && held + more > limit;
}
