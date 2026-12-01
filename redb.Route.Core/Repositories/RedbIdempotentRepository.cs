using Microsoft.Extensions.DependencyInjection;
using redb.Core;
using redb.Core.Data;
using redb.Core.Exceptions;
using redb.Core.Models.Contracts;
using redb.Core.Models.Entities;
using redb.Route.Abstractions;
using redb.Route.RedbCore.Models;

namespace redb.Route.RedbCore.Repositories;

/// <summary>
/// Idempotent repository backed by redb.Core props storage.
/// Works on any redb-supported database (PostgreSQL, SQL Server, SQLite) via
/// <see cref="IRedbService"/> without raw DDL — the scheme is managed automatically
/// through <see cref="IdempotentEntryProps"/>.
/// <para>
/// Opens a fresh <see cref="IRedbService"/> scope per operation, so it is safe for concurrent use from multiple route
/// threads: from an <see cref="IServiceScopeFactory"/>, or from any source of <see cref="RedbScope"/>, such as a named
/// redb instance of the route context (<c>context.CreateRedbScope(name)</c>).
/// </para>
/// <para>
/// <b>Identity strategy:</b> each entry stores its composite identity
/// <c>"{ProcessorName}:{MessageKey}"</c> twice: in the indexed <see cref="IRedbObject.Name"/>
/// column (readable, O(log n) lookups via <c>IX__objects__name</c>) and in
/// <see cref="IRedbObject.ValueUnique"/>, which the core guards with the per-scheme UNIQUE
/// index <c>UIX__objects__scheme_unique</c> on every provider. A composite longer than
/// 440 characters (client keys can be arbitrary) is normalized to a readable prefix plus a
/// SHA-256 tail so it fits both columns on every provider.
/// </para>
/// <para>
/// <b>Cluster safety:</b> concurrent <see cref="Add(string, CancellationToken)"/> calls for one key race to insert the
/// same <c>ValueUnique</c>; the database lets exactly one row through and the loser's typed
/// <see cref="RedbUniqueViolationException"/> is treated as «already processed» — first wins,
/// nobody crashes, at-most-once holds across threads and cluster nodes. Entries created by
/// older versions carry no <c>ValueUnique</c>; the <c>Name</c> lookups still find them, so no
/// backfill is required.
/// </para>
/// </summary>
public sealed class RedbIdempotentRepository : IIdempotentRepository
{
    private readonly Func<RedbScope> _openScope;
    private readonly RedbIdempotentOptions _options;
    private bool _schemeEnsured;

    // Higher retry budget: multi-process TFM runs cause heavy cross-table contention on MsSql
    private const int MaxRetries = 5;
    private const int BaseDelayMs = 200;

    /// <summary>Creates a repository over the <see cref="IRedbService"/> of the scopes <paramref name="scopeFactory"/> opens.</summary>
    public RedbIdempotentRepository(IServiceScopeFactory scopeFactory, RedbIdempotentOptions options)
        : this(OpenFrom(scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory))), options)
    {
    }

    /// <summary>
    /// Creates a repository over the redb scopes <paramref name="openScope"/> opens, one per operation; the repository
    /// disposes each. A named instance of a route context: <c>() =&gt; context.CreateRedbScope("orders")</c>.
    /// </summary>
    public RedbIdempotentRepository(Func<RedbScope> openScope, RedbIdempotentOptions options)
    {
        ArgumentNullException.ThrowIfNull(openScope);
        ArgumentNullException.ThrowIfNull(options);
        _openScope = openScope;
        _options = options;
    }

    private static Func<RedbScope> OpenFrom(IServiceScopeFactory scopeFactory) => () =>
    {
        var scope = scopeFactory.CreateScope();
        try
        {
            return new RedbScope(scope.ServiceProvider.GetRequiredService<IRedbService>(), scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    };

    /// <summary>
    /// True: inside an ambient transaction redb writes on the transaction's connection (core <c>AmbientConnectionRegistry</c>,
    /// on every provider — SQLite through a transaction of its own enlisted with the scope), so the key commits and rolls
    /// back with the work of the <c>.Transacted()</c> block.
    /// </summary>
    public bool JoinsAmbientTransaction => true;

    /// <summary>
    /// Composite identity name for a (processor, key) pair. Stored in the indexed
    /// <c>_objects._name</c> column for fast lookup and in <c>_objects._value_unique</c>
    /// for the database-enforced uniqueness guarantee.
    /// </summary>
    private string ComposeName(string key) => ComposeEntryName(_options.ProcessorName, key);

    /// <summary>
    /// <c>"{processorName}:{key}"</c>, normalized by the shared <see cref="RedbUniqueKey"/>
    /// helper (440-char cap, SHA-256 tail for over-long composites). Internal so tests can
    /// compute the stored identity without copying the format.
    /// </summary>
    internal static string ComposeEntryName(string processorName, string key)
        => RedbUniqueKey.Normalize($"{processorName}:{key}");

    /// <inheritdoc/>
    public Task<bool> Add(string key, CancellationToken ct = default) => Add(key, restampAfter: null, claimId: null, ct);

    /// <summary>
    /// <see cref="Add(string, CancellationToken)"/>; with <paramref name="restampAfter"/>, an insert that took longer than
    /// that is stamped again in its own transaction before it commits, so the entry never becomes visible already aged
    /// by a lock wait (a claim stamped before an insert that then waits would look abandoned the moment it appears).
    /// <paramref name="claimId"/> is the entry's <see cref="IdempotentEntryProps.ClaimId"/>.
    /// </summary>
    private async Task<bool> Add(string key, TimeSpan? restampAfter, string? claimId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        await EnsureSchemeAsync().ConfigureAwait(false);

        if (_options.Ttl.HasValue)
            await CleanupExpiredAsync(ct).ConfigureAwait(false);

        var entryName = ComposeName(key);

        return await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            // Indexed lookup by composite name (IX__objects__name).
            // Defensive Props filter guards against any name collision from foreign schemes
            // that happen to share the same name format.
            var existing = await redb.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Name == entryName)
                .ToListAsync()
                .ConfigureAwait(false);

            if (existing.Any(e => IsEntryOf(e, key)))
                return false;

            var entry = new RedbObject<IdempotentEntryProps>
            {
                name = entryName,
                ValueUnique = entryName,
                Props = new IdempotentEntryProps
                {
                    ProcessorName = _options.ProcessorName,
                    MessageKey = key,
                    CreatedAt = DateTimeOffset.UtcNow,
                    Confirmed = false,
                    ClaimId = claimId
                }
            };

            try
            {
                if (restampAfter is not { } threshold)
                    await redb.SaveAsync(entry).ConfigureAwait(false);
                else
                    await redb.Context.ExecuteAtomicAsync(async () =>
                    {
                        await redb.SaveAsync(entry).ConfigureAwait(false);
                        var now = DateTimeOffset.UtcNow;
                        if (now - entry.Props.CreatedAt <= threshold) return;
                        entry.Props.CreatedAt = now;
                        await redb.SaveAsync(entry).ConfigureAwait(false);
                    }, ct).ConfigureAwait(false);
            }
            catch (RedbUniqueViolationException)
            {
                // Lost the creation race: a concurrent Add committed this key between our
                // lookup and insert. First wins — the message is already claimed.
                return false;
            }
            return true;
        }, MaxRetries, BaseDelayMs);
    }

    /// <inheritdoc/>
    public async Task Confirm(string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await EnsureSchemeAsync().ConfigureAwait(false);

        var entryName = ComposeName(key);

        await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var items = await redb.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Name == entryName)
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var item in items)
            {
                if (!IsEntryOf(item, key)) continue;
                item.Props.Confirmed = true;
                await redb.SaveAsync(item).ConfigureAwait(false);
            }
        }, MaxRetries, BaseDelayMs);
    }

    /// <inheritdoc/>
    public async Task Remove(string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await EnsureSchemeAsync().ConfigureAwait(false);

        var entryName = ComposeName(key);

        await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var items = await redb.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Name == entryName)
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var item in items)
            {
                if (!IsEntryOf(item, key)) continue;
                await redb.DeleteAsync(item).ConfigureAwait(false);
            }
        }, MaxRetries, BaseDelayMs);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Confirms the entry only while its <see cref="IdempotentEntryProps.ClaimId"/> is <paramref name="token"/>. The entry is
    /// read and then saved; a takeover between the two replaces the entry under a new object, and the save of the old one
    /// then loses on <c>ValueUnique</c> and answers false. When the save lands between the takeover's delete and its insert,
    /// the old entry comes back confirmed (the default missing-object strategy inserts it again), the takeover's insert
    /// loses and answers in flight, and the next claim finds the message processed, which it was.
    /// </remarks>
    public async Task<bool> Confirm(string key, string? token, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (token is null)
        {
            await Confirm(key, ct).ConfigureAwait(false);
            return true;
        }
        await EnsureSchemeAsync().ConfigureAwait(false);

        var entryName = ComposeName(key);
        return await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var held = (await redb.Query<IdempotentEntryProps>()
                    .WhereRedb(x => x.Name == entryName)
                    .ToListAsync()
                    .ConfigureAwait(false))
                .FirstOrDefault(e => IsEntryOf(e, key) && e.Props.ClaimId == token);
            if (held is null)
                return false;
            if (held.Props.Confirmed)
                return true;
            held.Props.Confirmed = true;
            try
            {
                await redb.SaveAsync(held).ConfigureAwait(false);
            }
            catch (RedbUniqueViolationException)
            {
                return false;
            }
            return true;
        }, MaxRetries, BaseDelayMs).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Deletes the entry only while its <see cref="IdempotentEntryProps.ClaimId"/> is <paramref name="token"/>, by its object
    /// id: an entry a takeover put in its place is another object and stays.
    /// </remarks>
    public async Task<bool> Release(string key, string? token, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (token is null)
        {
            await Remove(key, ct).ConfigureAwait(false);
            return true;
        }
        await EnsureSchemeAsync().ConfigureAwait(false);

        var entryName = ComposeName(key);
        return await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var held = (await redb.Query<IdempotentEntryProps>()
                    .WhereRedb(x => x.Name == entryName)
                    .ToListAsync()
                    .ConfigureAwait(false))
                .FirstOrDefault(e => IsEntryOf(e, key) && e.Props.ClaimId == token);
            return held is not null && await redb.DeleteAsync(held.Id).ConfigureAwait(false);
        }, MaxRetries, BaseDelayMs).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> Contains(string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await EnsureSchemeAsync().ConfigureAwait(false);

        var entryName = ComposeName(key);

        return await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var items = await redb.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Name == entryName)
                .ToListAsync()
                .ConfigureAwait(false);

            return items.Any(e => IsEntryOf(e, key));
        }, MaxRetries, BaseDelayMs);
    }

    /// <inheritdoc/>
    public async Task Clear(CancellationToken ct = default)
    {
        await EnsureSchemeAsync().ConfigureAwait(false);

        await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            // Bulk clear is scope-wide; name-prefix filter not used (would require LIKE),
            // so we fall back to the Props-level scan here.
            var items = await redb.Query<IdempotentEntryProps>()
                .Where(e => e.ProcessorName == _options.ProcessorName)
                .ToListAsync()
                .ConfigureAwait(false);

            if (items.Count > 0)
                await redb.DeleteAsync((IEnumerable<IRedbObject>)items).ConfigureAwait(false);
        }, MaxRetries, BaseDelayMs);
    }

    /// <inheritdoc/>
    public async Task<IdempotentClaim> Claim(string key, TimeSpan? abandonedAfter, CancellationToken ct = default) =>
        (await Lease(key, abandonedAfter, ct).ConfigureAwait(false)).Outcome;

    /// <inheritdoc/>
    /// <remarks>
    /// The token is a new random id kept in the entry's <see cref="IdempotentEntryProps.ClaimId"/>.
    /// Answered from the entry's <see cref="IdempotentEntryProps.Confirmed"/> and <see cref="IdempotentEntryProps.CreatedAt"/>.
    /// An abandoned claim is taken over by deleting the entry that was read, by its object id, and inserting a new one: a
    /// caller that read the same stale entry deletes nothing that is new (its delete finds no object, or its insert loses
    /// on <c>ValueUnique</c>) and answers <see cref="IdempotentClaim.InFlight"/>. Inside an ambient transaction both run
    /// on the transaction's connection, as <see cref="Add(string, CancellationToken)"/> does.
    /// <para>
    /// The age is <see cref="IdempotentEntryProps.CreatedAt"/> against this node's clock, so
    /// <paramref name="abandonedAfter"/> must stay far above the clock skew between nodes. An insert that waits on locks
    /// for longer than a tenth of <paramref name="abandonedAfter"/> is stamped again before it commits: a claim stamped
    /// before such a wait would look abandoned the moment it became visible, and another node would take it over.
    /// </para>
    /// </remarks>
    public async Task<IdempotentLease> Lease(string key, TimeSpan? abandonedAfter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        var token = Guid.NewGuid().ToString("N");
        var claim = await ClaimAsync(key, abandonedAfter, token, ct).ConfigureAwait(false);
        return new IdempotentLease(claim, claim is IdempotentClaim.Claimed or IdempotentClaim.TakenOver ? token : null);
    }

    private async Task<IdempotentClaim> ClaimAsync(string key, TimeSpan? abandonedAfter, string token, CancellationToken ct)
    {
        TimeSpan? restamp = abandonedAfter is { } after ? after / 10 : null;
        if (await Add(key, restamp, token, ct).ConfigureAwait(false))
            return IdempotentClaim.Claimed;

        var entryName = ComposeName(key);
        var held = await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var items = await scope.Service.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Name == entryName)
                .ToListAsync()
                .ConfigureAwait(false);
            return items.FirstOrDefault(e => IsEntryOf(e, key));
        }, MaxRetries, BaseDelayMs).ConfigureAwait(false);

        if (held is null)
            // Released between the insert and the read: claim it again.
            return await Add(key, restamp, token, ct).ConfigureAwait(false) ? IdempotentClaim.Claimed : IdempotentClaim.InFlight;
        if (held.Props.Confirmed)
            return IdempotentClaim.Confirmed;
        if (abandonedAfter is not { } age || DateTimeOffset.UtcNow - held.Props.CreatedAt <= age)
            return IdempotentClaim.InFlight;

        // Read again right before the delete: a holder that confirmed meanwhile, or another caller that already took the
        // claim over, keeps its entry. The delete by id cannot itself test the flag, so a confirmation landing between
        // this read and the delete is still lost; that window is the at-least-once of a takeover.
        var heldId = held.Id;
        var outcome = await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var current = await scope.Service.Query<IdempotentEntryProps>()
                .WhereRedb(x => x.Id == heldId)
                .ToListAsync()
                .ConfigureAwait(false);
            if (current.Count != 1 || current[0].Props is not { } now || now.CreatedAt != held.Props.CreatedAt)
                return IdempotentClaim.InFlight;
            if (now.Confirmed)
                return IdempotentClaim.Confirmed;
            return await scope.Service.DeleteAsync(heldId).ConfigureAwait(false) ? IdempotentClaim.TakenOver : IdempotentClaim.InFlight;
        }, MaxRetries, BaseDelayMs).ConfigureAwait(false);
        if (outcome != IdempotentClaim.TakenOver)
            return outcome;

        // A new entry: ValueUnique lets one caller through.
        return await Add(key, restamp, token, ct).ConfigureAwait(false) ? IdempotentClaim.TakenOver : IdempotentClaim.InFlight;
    }

    /// <summary>
    /// Whether <paramref name="entry"/> is the entry of <paramref name="key"/> for this processor. An entry another caller is
    /// deleting at that moment can come back without its props: it is passed over, as one already gone.
    /// </summary>
    private bool IsEntryOf(RedbObject<IdempotentEntryProps> entry, string key) =>
        entry.Props is { } props && props.ProcessorName == _options.ProcessorName && props.MessageKey == key;

    private async Task EnsureSchemeAsync()
    {
        if (_schemeEnsured) return;

        using var scope = _openScope();
        var redb = scope.Service;
        await redb.SyncSchemeAsync<IdempotentEntryProps>().ConfigureAwait(false);
        _schemeEnsured = true;
    }

    private async Task CleanupExpiredAsync(CancellationToken ct)
    {
        if (_options.Ttl is not { } ttl) return;

        var cutoff = DateTimeOffset.UtcNow.Subtract(ttl);

        await DeadlockRetryHelper.ExecuteWithRetryAsync(async () =>
        {
            using var scope = _openScope();
            var redb = scope.Service;

            var expired = await redb.Query<IdempotentEntryProps>()
                .Where(e => e.ProcessorName == _options.ProcessorName && e.CreatedAt < cutoff)
                .ToListAsync()
                .ConfigureAwait(false);

            if (expired.Count > 0)
                await redb.DeleteAsync((IEnumerable<IRedbObject>)expired).ConfigureAwait(false);
        }, MaxRetries, BaseDelayMs);
    }
}
