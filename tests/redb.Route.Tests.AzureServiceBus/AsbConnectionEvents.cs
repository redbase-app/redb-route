using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace redb.Route.Tests.AzureServiceBus;

/// <summary>
/// Counts, in this process, the peeks of the Service Bus client (its <c>Azure-Messaging-ServiceBus</c> event source)
/// and the AMQP connections opened and closed under it (the <c>Microsoft-Azure-Amqp</c> event source), and keeps each
/// of them with its time on the given clock. The counts start when the listener is made and stop when it is disposed.
/// </summary>
internal sealed class AsbConnectionEvents : EventListener
{
    private readonly Stopwatch? _clock;
    private readonly ConcurrentQueue<string> _timeline = new();
    private int _peeksStarted;
    private int _peeksCompleted;
    private int _connectionsOpened;
    private int _connectionsClosed;

    /// <param name="clock">The clock the timeline is kept on.</param>
    public AsbConnectionEvents(Stopwatch clock)
    {
        _clock = clock;
    }

    /// <summary>The peeks the client started.</summary>
    public int PeeksStarted => Volatile.Read(ref _peeksStarted);

    /// <summary>The peeks the namespace answered.</summary>
    public int PeeksCompleted => Volatile.Read(ref _peeksCompleted);

    /// <summary>The AMQP connections opened.</summary>
    public int ConnectionsOpened => Volatile.Read(ref _connectionsOpened);

    /// <summary>The AMQP connections closed.</summary>
    public int ConnectionsClosed => Volatile.Read(ref _connectionsClosed);

    /// <summary>The counted events in order, each with its second on the clock.</summary>
    public string Timeline => string.Join(", ", _timeline);

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name is "Azure-Messaging-ServiceBus" or "Microsoft-Azure-Amqp")
            EnableEvents(eventSource, EventLevel.Verbose, EventKeywords.All);
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        switch (eventData.EventName)
        {
            case "PeekMessageStart":
                Interlocked.Increment(ref _peeksStarted);
                break;
            case "PeekMessageComplete":
                Interlocked.Increment(ref _peeksCompleted);
                break;
            case "AmqpOpenConnection":
                Interlocked.Increment(ref _connectionsOpened);
                break;
            case "AmqpCloseConnection":
                Interlocked.Increment(ref _connectionsClosed);
                break;
            default:
                return;
        }
        // The base constructor enables the sources before this one has run.
        if (_clock is not null)
            _timeline.Enqueue($"{eventData.EventName} {_clock.Elapsed.TotalSeconds:0.0}");
    }
}
