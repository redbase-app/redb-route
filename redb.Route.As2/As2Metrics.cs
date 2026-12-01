using System.Diagnostics.Metrics;
using redb.Route.Telemetry;

namespace redb.Route.As2;

/// <summary>AS2 counters, on the canonical meter <see cref="RouteMetrics.MeterName"/>.</summary>
internal static class As2Metrics
{
    private static readonly Meter Meter = new(RouteMetrics.MeterName);

    /// <summary>Asynchronous MDNs the receiver gave up on after its attempts.</summary>
    public static readonly Counter<long> AsyncMdnFailed =
        Meter.CreateCounter<long>("redb.route.as2.mdn.async_failed", "receipts", "Asynchronous MDNs not delivered after every attempt.");

    /// <summary>Messages refused because every asynchronous MDN slot was taken.</summary>
    public static readonly Counter<long> AsyncMdnRejected =
        Meter.CreateCounter<long>("redb.route.as2.mdn.async_rejected", "messages", "Messages refused because every asynchronous MDN slot was taken.");
}
