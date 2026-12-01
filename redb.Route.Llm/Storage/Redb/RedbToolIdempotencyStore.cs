using System.Collections.Concurrent;
using redb.Core;
using redb.Core.Exceptions;
using redb.Core.Models.Entities;
using redb.Route.Abstractions;
using redb.Route.Llm.Engine.Storage;
using redb.Route.Llm.Storage.Redb.Schemas;
using redb.Route.RedbCore;
using redb.Route.RedbCore.Extensions;
using redb.Route.RedbCore.Repositories;

namespace redb.Route.Llm.Storage.Redb;

/// <summary>
/// REDB-backed <see cref="IToolIdempotencyStore"/>. Reservations are tracked by a
/// <see cref="RedbIdempotentRepository"/> (processor name <c>llm-tool-idempotency</c>) over the same redb the tool
/// outputs go to: the instance the endpoint's <c>?redb=</c> names, else the constructor's default name, else the
/// context's default redb. One rule for every case, so a reservation never sits in another database than the output it
/// guards. The scope of that redb is opened per operation, on first use. Idempotent tool outputs
/// are persisted in a <see cref="ToolIdempotencyProps"/> row whose composite
/// key <c>"llm-tool:{conv}:{toolUseId}"</c> lives in <c>_objects.value_string</c>
/// (partial index on PostgreSQL/SQLite; MSSQL cannot index NVARCHAR(MAX)) and,
/// normalized, in <c>_objects._value_unique</c> — the per-scheme unique index
/// keeps a raced completion on a single row. The dedicated scheme keeps
/// idempotency rows physically separate from <see cref="ToolCacheProps"/>
/// content-hash entries — lookups touch a single scheme partition.
/// On a duplicate, the previously-saved output is returned and the model
/// never sees a second side effect.
/// <para>
/// The store does not own an <see cref="IRedbService"/> instance — each call
/// resolves one through <c>IRouteContext.GetRedbService(name, exchange)</c>,
/// which honours the per-exchange scope cache. The redb name is read from
/// <c>exchange.Properties[LlmKeys.RedbName]</c> (set by the LLM endpoint URI),
/// falling back to the constructor-supplied default name and then to the host's
/// default unnamed instance.
/// </para>
/// </summary>
public sealed class RedbToolIdempotencyStore : IToolIdempotencyStore
{
    private readonly IRouteContext _context;
    private readonly string? _defaultRedbName;
    // Keyed by the redb name; the empty key is the context's default redb.
    private readonly ConcurrentDictionary<string, IIdempotentRepository> _reservations = new(StringComparer.Ordinal);

    /// <summary>The processor name of the reservations.</summary>
    private const string ReservationProcessorName = "llm-tool-idempotency";

    /// <summary>
    /// Creates the store over <paramref name="context"/>'s redb: the instance <paramref name="defaultRedbName"/> names
    /// (an endpoint's <c>?redb=</c> overrides it per exchange), else the context's default redb. Reservations and cached
    /// outputs are kept there together.
    /// </summary>
    public RedbToolIdempotencyStore(IRouteContext context, string? defaultRedbName = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _defaultRedbName = defaultRedbName;
    }

    private string? RedbNameOf(IExchange? exchange)
    {
        if (exchange is not null
            && exchange.Properties.TryGetValue(LlmKeys.RedbName, out var raw)
            && raw is string s && s.Length > 0)
            return s;
        return string.IsNullOrEmpty(_defaultRedbName) ? null : _defaultRedbName;
    }

    /// <summary>
    /// The service the output row is read and written on. With an exchange it is the exchange's service. Without one
    /// the call opens a scope of its own and hands it back in <paramref name="owned"/> for the caller to dispose, as
    /// the reservation does: the context's single instance would put concurrent calls on one connection.
    /// </summary>
    private IRedbService Resolve(IExchange? exchange, out RedbScope? owned)
    {
        var name = RedbNameOf(exchange);
        if (exchange is not null)
        {
            owned = null;
            return _context.GetRedbService(name ?? string.Empty, exchange);
        }
        owned = OpenScope(name ?? string.Empty);
        return owned.Service;
    }

    private IIdempotentRepository ReservationsOf(IExchange? exchange)
        => _reservations.GetOrAdd(RedbNameOf(exchange) ?? string.Empty, name => new RedbIdempotentRepository(
            () => OpenScope(name),
            new RedbIdempotentOptions { ProcessorName = ReservationProcessorName }));

    private RedbScope OpenScope(string name)
    {
        try
        {
            return _context.CreateRedbScope(name.Length == 0 ? null : name);
        }
        catch (InvalidOperationException ex)
        {
            var where = name.Length == 0
                ? "the route context's default redb"
                : $"the redb instance '{name}'";
            throw new InvalidOperationException(
                $"AddRedbLlmStorage: the tool idempotency reservation is kept in {where}, but the route context cannot " +
                $"open a redb scope for it: {ex.Message} Register redb in the context's container (services.AddRedb... " +
                "or AddRedbPro), or name an instance the context has (AddRedbLlmStorage(\"name\") or ?redb= on the endpoint).",
                ex);
        }
    }

    /// <inheritdoc />
    public async Task<ToolIdempotencyReservation> TryReserveAsync(string conversationId, string toolUseId, IExchange? exchange = null, CancellationToken ct = default)
    {
        var key = BuildKey(conversationId, toolUseId);
        var fresh = await ReservationsOf(exchange).Add(key, ct).ConfigureAwait(false);
        if (fresh) return ToolIdempotencyReservation.NewReservation;

        var redb = Resolve(exchange, out var owned);
        await using var scope = owned;
        var cached = await LoadCachedOutputAsync(redb, key).ConfigureAwait(false);
        return ToolIdempotencyReservation.Hit(cached ?? "{}");
    }

    /// <inheritdoc />
    public async Task CompleteAsync(string conversationId, string toolUseId, string outputJson, IExchange? exchange = null, CancellationToken ct = default)
    {
        var key = BuildKey(conversationId, toolUseId);
        var redb = Resolve(exchange, out var owned);
        await using var scope = owned;

        var row = await redb.Query<ToolIdempotencyProps>()
            .WhereRedb(x => x.ValueUnique == RedbUniqueKey.Normalize(key))
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (row is null)
        {
            // The composite key rides in _value_unique: the reservation protocol makes
            // a second completer rare (release + re-reserve, crash recovery), but when
            // one appears the unique index keeps the output on a single row.
            row = new RedbObject<ToolIdempotencyProps>
            {
                value_string = key,
                ValueUnique = RedbUniqueKey.Normalize(key),
                Props = new ToolIdempotencyProps
                {
                    ToolName = null,
                    OutputJson = outputJson,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                }
            };
            try
            {
                await redb.SaveAsync(row).ConfigureAwait(false);
            }
            catch (RedbUniqueViolationException)
            {
                // Lost the creation race — write this completion onto the winner's row.
                var winnerKey = row.ValueUnique;
                var winner = await redb.Query<ToolIdempotencyProps>()
                    .WhereRedb(x => x.ValueUnique == winnerKey)
                    .FirstOrDefaultAsync()
                    .ConfigureAwait(false);
                if (winner is null) throw; // the key vanished again (released mid-race)

                winner.Props.OutputJson = outputJson;
                winner.date_modify = DateTimeOffset.UtcNow;
                await redb.SaveAsync(winner).ConfigureAwait(false);
            }
        }
        else
        {
            row.Props.OutputJson = outputJson;
            row.date_modify = DateTimeOffset.UtcNow;
            await redb.SaveAsync(row).ConfigureAwait(false);
        }
        await ReservationsOf(exchange).Confirm(key, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string conversationId, string toolUseId, IExchange? exchange = null, CancellationToken ct = default)
    {
        var key = BuildKey(conversationId, toolUseId);
        await ReservationsOf(exchange).Remove(key, ct).ConfigureAwait(false);

        var redb = Resolve(exchange, out var owned);
        await using var scope = owned;
        var row = await redb.Query<ToolIdempotencyProps>()
            .WhereRedb(x => x.ValueUnique == RedbUniqueKey.Normalize(key))
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (row is not null)
            await redb.SoftDeleteAsync([row]).ConfigureAwait(false);
    }

    private static async Task<string?> LoadCachedOutputAsync(IRedbService redb, string key)
    {
        var row = await redb.Query<ToolIdempotencyProps>()
            .WhereRedb(x => x.ValueUnique == RedbUniqueKey.Normalize(key))
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        return row?.Props.OutputJson;
    }

    private static string BuildKey(string conversationId, string toolUseId) =>
        $"llm-tool:{conversationId}:{toolUseId}";
}
