namespace redb.Route.Tcp;

/// <summary>
/// Lets one log line through per interval and counts the events in between, so a flood of refused or failed
/// connections gives one line with a count instead of one line each.
/// </summary>
internal sealed class TcpLogThrottle(long intervalMs)
{
    private long _count;
    private long _loggedAt = -intervalMs;

    /// <summary>Counts one event; true when a line is due, with the events since the last line.</summary>
    public bool Take(out long count)
    {
        Interlocked.Increment(ref _count);
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _loggedAt);
        if (now - last < intervalMs || Interlocked.CompareExchange(ref _loggedAt, now, last) != last)
        {
            count = 0;
            return false;
        }

        count = Interlocked.Exchange(ref _count, 0);
        return true;
    }
}
