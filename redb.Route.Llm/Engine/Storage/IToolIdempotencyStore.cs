using redb.Route.Abstractions;

namespace redb.Route.Llm.Engine.Storage;

/// <summary>
/// Tracks tool invocations so that retried or duplicated tool calls produce a
/// single side effect. The contract is intentionally a thin wrapper over
/// <see cref="IIdempotentRepository"/> — the redb-backed implementation reuses
/// the existing <c>IdempotentEntryProps</c> table to avoid duplicating schema.
/// <para>
/// The optional <c>exchange</c> parameter on every method carries the route
/// pipeline's current exchange; REDB-backed implementations resolve a
/// per-exchange <see cref="redb.Core.IRedbService"/> through
/// <c>IRouteContext.GetRedbService(name, exchange)</c>. In-memory
/// implementations ignore it.
/// Without an exchange a redb-backed implementation opens a redb scope of its own for the call. That scope joins an
/// ambient <see cref="System.Transactions.Transaction"/> (a <see cref="System.Transactions.TransactionScope"/>, a
/// route's <c>.Transacted()</c>) as every redb connection does, but not a transaction begun on the context's shared
/// <c>IRedbService</c> (<c>ExecuteAtomicAsync</c>, <c>BeginTransaction</c>), which it does not see: pass the exchange,
/// or use a <c>TransactionScope</c>, when the call must commit or roll back with that work. In-memory implementations
/// take part in no transaction.
/// </para>
/// </summary>
public interface IToolIdempotencyStore
{
    /// <summary>
    /// Attempts to reserve <paramref name="toolUseId"/> for the given conversation.
    /// Returns the cached result on a duplicate, or <see cref="ToolIdempotencyReservation.NewReservation"/>
    /// when the caller should execute the tool and finalize via <see cref="CompleteAsync"/>.
    /// </summary>
    Task<ToolIdempotencyReservation> TryReserveAsync(
        string conversationId,
        string toolUseId,
        IExchange? exchange = null,
        CancellationToken ct = default);

    /// <summary>Persists the tool output JSON for the previously-reserved key.</summary>
    Task CompleteAsync(
        string conversationId,
        string toolUseId,
        string outputJson,
        IExchange? exchange = null,
        CancellationToken ct = default);

    /// <summary>Releases the reservation on failure so a retry can re-run the tool.</summary>
    Task ReleaseAsync(
        string conversationId,
        string toolUseId,
        IExchange? exchange = null,
        CancellationToken ct = default);
}

/// <summary>Outcome of <see cref="IToolIdempotencyStore.TryReserveAsync"/>.</summary>
public sealed class ToolIdempotencyReservation
{
    /// <summary>True when this caller owns the reservation and must execute the tool.</summary>
    public required bool IsNew { get; init; }

    /// <summary>Cached output JSON when <see cref="IsNew"/> is false and the prior call completed.</summary>
    public string? CachedOutputJson { get; init; }

    /// <summary>Sentinel reservation indicating the caller must execute the tool.</summary>
    public static readonly ToolIdempotencyReservation NewReservation = new() { IsNew = true };

    /// <summary>Builds a hit reservation that returns the previously-recorded output.</summary>
    public static ToolIdempotencyReservation Hit(string outputJson) => new()
    {
        IsNew = false,
        CachedOutputJson = outputJson
    };
}

/// <summary>
/// In-memory idempotency store backed by a thin <see cref="IIdempotentRepository"/>
/// composition — the registered repository handles the dedup key, an internal
/// dictionary remembers the cached output.
/// <para>
/// With a <c>ttl</c>, a completed call is forgotten that long after it completed: its key leaves the repository and
/// its output leaves the store, lazily, on a later reservation (no timer). A reservation still in flight (reserved,
/// neither completed nor released) is never aged out, so a second run of the same call cannot start while the first is
/// still running, however long it takes. Without a ttl nothing expires.
/// </para>
/// </summary>
public sealed class InMemoryToolIdempotencyStore : IToolIdempotencyStore
{
    private sealed record Completed(string OutputJson, DateTimeOffset At);

    private readonly IIdempotentRepository _repository;
    private readonly TimeSpan? _ttl;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Completed> _outputs = new(StringComparer.Ordinal);

    /// <summary>Creates a store over the given idempotency repository.</summary>
    /// <param name="repository">Keeps the reservation keys.</param>
    /// <param name="ttl">How long a completed call is remembered after it completed; null keeps it for the life of the store.</param>
    /// <param name="time">The clock the ttl is measured with; <see cref="TimeProvider.System"/> by default.</param>
    public InMemoryToolIdempotencyStore(IIdempotentRepository repository, TimeSpan? ttl = null, TimeProvider? time = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        if (ttl is { } t && t <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ttl), ttl, "The ttl must be positive.");
        _ttl = ttl;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<ToolIdempotencyReservation> TryReserveAsync(string conversationId, string toolUseId, IExchange? exchange = null, CancellationToken ct = default)
    {
        if (_ttl is { } ttl)
            await EvictCompletedBeforeAsync(_time.GetUtcNow() - ttl, ct).ConfigureAwait(false);

        var key = BuildKey(conversationId, toolUseId);
        var added = await _repository.Add(key, ct).ConfigureAwait(false);
        if (added) return ToolIdempotencyReservation.NewReservation;

        return _outputs.TryGetValue(key, out var cached)
            ? ToolIdempotencyReservation.Hit(cached.OutputJson)
            : ToolIdempotencyReservation.Hit("{}");
    }

    /// <inheritdoc />
    public async Task CompleteAsync(string conversationId, string toolUseId, string outputJson, IExchange? exchange = null, CancellationToken ct = default)
    {
        var key = BuildKey(conversationId, toolUseId);
        _outputs[key] = new Completed(outputJson, _time.GetUtcNow());
        await _repository.Confirm(key, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string conversationId, string toolUseId, IExchange? exchange = null, CancellationToken ct = default)
    {
        var key = BuildKey(conversationId, toolUseId);
        _outputs.TryRemove(key, out _);
        await _repository.Remove(key, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets every call completed before <paramref name="cutoff"/>: the key first, so a concurrent reservation either
    /// still finds key and output or starts afresh, never a key without its output; then exactly the output that was
    /// read, so an output a new run of the same call wrote in between stays.
    /// </summary>
    private async Task EvictCompletedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        foreach (var entry in _outputs)
        {
            if (entry.Value.At >= cutoff) continue;
            await _repository.Remove(entry.Key, ct).ConfigureAwait(false);
            _outputs.TryRemove(entry);
        }
    }

    private static string BuildKey(string conversationId, string toolUseId) =>
        $"llm-tool:{conversationId}:{toolUseId}";
}
