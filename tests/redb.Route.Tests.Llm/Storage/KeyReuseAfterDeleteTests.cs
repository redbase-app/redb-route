using Microsoft.Extensions.DependencyInjection;
using redb.Core;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Llm.Engine.Governance;
using redb.Route.Llm.Engine.Storage;
using redb.Route.Llm.Storage.Redb;
using redb.Route.Llm.Storage.Redb.Schemas;
using redb.Route.RedbCore;
using redb.Route.RedbCore.Models;
using redb.Route.RedbCore.Repositories;

namespace redb.Route.Tests.Llm.Storage;

/// <summary>
/// The stores that delete an object and insert it again under the same key: the key is free for the insert right after
/// the delete, a hundred times in a row and in a race of two scopes, and one live row per key remains. Covers the Route
/// idempotent repository (remove, release, takeover of an abandoned claim, expiry), the tool result cache (expiry), the
/// tool idempotency store (release), the knowledge store (delete) and the cost budget (reset). The Route repository is
/// tested here because this fixture runs on all three engines (REDB_PROVIDER).
/// </summary>
[Collection("StoragePro")]
public sealed class KeyReuseAfterDeleteTests
{
    private const int Rounds = 100;
    private const int RaceRounds = 50;

    private readonly StorageProFixture _fx;

    public KeyReuseAfterDeleteTests(StorageProFixture fx) => _fx = fx;

    private static string NewKey(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private RedbIdempotentRepository NewRepository(string processor, TimeSpan? ttl = null)
        => new(_fx.ScopeFactory, new RedbIdempotentOptions { ProcessorName = processor, Ttl = ttl });

    private Task<int> EntriesAsync(string processor, string key) => EntriesAsync(_fx.Redb, processor, key);

    private static async Task<int> EntriesAsync(IRedbService redb, string processor, string key)
        => (await redb.Query<IdempotentEntryProps>()
            .Where(p => p.ProcessorName == processor && p.MessageKey == key)
            .ToListAsync()).Count;

    private async Task<int> RowsAsync<TProps>(string key) where TProps : class, new()
        => (await _fx.Redb.Query<TProps>()
            .WhereRedb(o => o.ValueUnique == RedbUniqueKey.Normalize(key))
            .ToListAsync()).Count;

    /// <summary>
    /// Waits, up to five seconds, until every stored entry of the key is older than <paramref name="age"/> by its stored
    /// <see cref="IdempotentEntryProps.CreatedAt"/>: the repository judges age by that value, not by the test's clock.
    /// One millisecond more: a database may keep the time to the millisecond (SQLite does) and compare the cutoff at that
    /// precision, so within the same millisecond the entry is not older yet.
    /// </summary>
    private async Task WaitOlderThanAsync(string processor, string key, TimeSpan age)
    {
        age += TimeSpan.FromMilliseconds(1);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (true)
        {
            var created = (await _fx.Redb.Query<IdempotentEntryProps>()
                    .Where(p => p.ProcessorName == processor && p.MessageKey == key)
                    .ToListAsync())
                .Select(e => e.Props.CreatedAt)
                .ToList();
            var now = DateTimeOffset.UtcNow;
            if (created.TrueForAll(c => now - c > age)) return;
            now.Should().BeBefore(deadline,
                $"the entries stored at {string.Join(", ", created.Select(c => c.ToString("O")))} never got older than {age}");
            await Task.Delay(1);
        }
    }

    /// <summary>Runs <paramref name="body"/> on two route contexts, each over its own DI scope, at the same time.</summary>
    private async Task RaceAsync(Func<IRouteContext, Task> body)
    {
        using var start = new SemaphoreSlim(0, 2);
        async Task Side()
        {
            using var scope = _fx.ScopeFactory.CreateScope();
            var ctx = new RouteContext();
            ctx.SetServiceProvider(scope.ServiceProvider);
            ctx.AddService(typeof(IRedbService), scope.ServiceProvider.GetRequiredService<IRedbService>());
            await start.WaitAsync();
            await body(ctx);
        }
        var sides = new[] { Task.Run(Side), Task.Run(Side) };
        start.Release(2);
        await Task.WhenAll(sides);
    }

    // Route idempotent repository

    [Fact]
    public async Task Repository_RemoveThenAdd_TheKeyIsFreeEveryTime()
    {
        var processor = NewKey("rekey-remove");
        var repo = NewRepository(processor);

        for (var i = 0; i < Rounds; i++)
        {
            (await repo.Add("k")).Should().BeTrue($"round {i}: the key was removed before");
            await repo.Remove("k");
        }

        (await repo.Add("k")).Should().BeTrue();
        (await EntriesAsync(processor, "k")).Should().Be(1);
    }

    [Fact]
    public async Task Repository_ReleaseThenClaim_TheKeyIsFreeEveryTime()
    {
        var processor = NewKey("rekey-release");
        var repo = NewRepository(processor);

        for (var i = 0; i < Rounds; i++)
        {
            var lease = await repo.Lease("k", abandonedAfter: null);
            lease.Outcome.Should().Be(IdempotentClaim.Claimed, $"round {i}: the claim was released before");
            (await repo.Release("k", lease.Token)).Should().BeTrue();
        }

        (await EntriesAsync(processor, "k")).Should().Be(0);
    }

    [Fact]
    public async Task Repository_TakeoverOfAnAbandonedClaim_InsertsUnderTheSameKey()
    {
        var processor = NewKey("rekey-takeover");
        var repo = NewRepository(processor);
        var abandonedAfter = TimeSpan.FromMilliseconds(1);

        (await repo.Lease("k", abandonedAfter)).Outcome.Should().Be(IdempotentClaim.Claimed);
        for (var i = 0; i < Rounds; i++)
        {
            await WaitOlderThanAsync(processor, "k", abandonedAfter);
            (await repo.Lease("k", abandonedAfter)).Outcome.Should().Be(IdempotentClaim.TakenOver,
                $"round {i}: the held claim is older than {abandonedAfter}");
        }

        (await EntriesAsync(processor, "k")).Should().Be(1);
    }

    [Fact]
    public async Task Repository_ExpiredEntry_IsRemovedAndTheKeyAddedAgain()
    {
        var processor = NewKey("rekey-ttl");
        var repo = NewRepository(processor, ttl: TimeSpan.FromMilliseconds(1));

        for (var i = 0; i < Rounds; i++)
        {
            (await repo.Add("k")).Should().BeTrue($"round {i}: the previous entry has expired");
            await WaitOlderThanAsync(processor, "k", TimeSpan.FromMilliseconds(1));
        }

        (await EntriesAsync(processor, "k")).Should().Be(1);
    }

    [Fact]
    public async Task Repository_RemoveAndAdd_InTwoScopes_LeaveOneEntryAtMost()
    {
        var processor = NewKey("rekey-race");

        await RaceAsync(async ctx =>
        {
            var repo = NewRepository(processor);
            var redb = ctx.GetService<IRedbService>()!;
            for (var i = 0; i < RaceRounds; i++)
            {
                await repo.Add("k");
                (await EntriesAsync(redb, processor, "k")).Should().BeLessThanOrEqualTo(1);
                await repo.Remove("k");
            }
        });

        (await EntriesAsync(processor, "k")).Should().Be(0);
        (await NewRepository(processor).Add("k")).Should().BeTrue();
    }

    // Tool result cache

    [Fact]
    public async Task ToolCache_ExpiredEntry_IsDeletedAndSetAgain()
    {
        var key = NewKey("rekey-cache");
        var cache = new RedbToolResultCache(_fx.RouteContext);

        for (var i = 0; i < Rounds; i++)
        {
            await cache.SetAsync(key, $$"""{"v":{{i}}}""", ttl: TimeSpan.FromMilliseconds(1));
            // A read of an expired entry evicts it and misses; wait for that, up to five seconds.
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (await cache.GetAsync(key) is not null)
            {
                DateTimeOffset.UtcNow.Should().BeBefore(deadline, $"round {i}: the entry never expired");
                await Task.Delay(1);
            }
        }

        await cache.SetAsync(key, """{"v":"last"}""");
        (await cache.GetAsync(key)).Should().Be("""{"v":"last"}""");
        (await RowsAsync<ToolCacheProps>(key)).Should().Be(1);
    }

    [Fact]
    public async Task ToolCache_ExpiryAndSet_InTwoScopes_LeaveOneRowAtMost()
    {
        var key = NewKey("rekey-cache-race");

        await RaceAsync(async ctx =>
        {
            var cache = new RedbToolResultCache(ctx);
            for (var i = 0; i < RaceRounds; i++)
            {
                await cache.SetAsync(key, $$"""{"v":{{i}}}""", ttl: TimeSpan.FromMilliseconds(1));
                await Task.Delay(2);
                await cache.GetAsync(key);
            }
        });

        (await RowsAsync<ToolCacheProps>(key)).Should().BeLessThanOrEqualTo(1);
    }

    // Tool idempotency store

    [Fact]
    public async Task ToolIdempotency_ReleaseThenReserve_RunsTheCallAgainEveryTime()
    {
        var conversation = NewKey("rekey-tool");
        var store = new RedbToolIdempotencyStore(_fx.RouteContext);

        for (var i = 0; i < Rounds; i++)
        {
            (await store.TryReserveAsync(conversation, "tu")).IsNew.Should().BeTrue($"round {i}: the call was released before");
            await store.CompleteAsync(conversation, "tu", $$"""{"v":{{i}}}""");
            await store.ReleaseAsync(conversation, "tu");
        }

        (await store.TryReserveAsync(conversation, "tu")).IsNew.Should().BeTrue();
        await store.CompleteAsync(conversation, "tu", """{"v":"last"}""");
        var hit = await store.TryReserveAsync(conversation, "tu");
        hit.IsNew.Should().BeFalse();
        hit.CachedOutputJson.Should().Be("""{"v":"last"}""");
        (await RowsAsync<ToolIdempotencyProps>($"llm-tool:{conversation}:tu")).Should().Be(1);
    }

    [Fact]
    public async Task ToolIdempotency_ReserveCompleteRelease_InTwoScopes_LeaveOneRowAtMost()
    {
        var conversation = NewKey("rekey-tool-race");

        await RaceAsync(async ctx =>
        {
            var store = new RedbToolIdempotencyStore(ctx);
            for (var i = 0; i < RaceRounds; i++)
            {
                if (!(await store.TryReserveAsync(conversation, "tu")).IsNew) continue;
                await store.CompleteAsync(conversation, "tu", $$"""{"v":{{i}}}""");
                await store.ReleaseAsync(conversation, "tu");
            }
        });

        (await RowsAsync<ToolIdempotencyProps>($"llm-tool:{conversation}:tu")).Should().BeLessThanOrEqualTo(1);
    }

    // Knowledge store

    [Fact]
    public async Task Knowledge_DeleteThenUpsert_InsertsUnderTheSameIdEveryTime()
    {
        var id = NewKey("rekey-chunk");
        var store = new RedbKnowledgeStore(_fx.RouteContext);

        for (var i = 0; i < Rounds; i++)
        {
            await store.UpsertAsync(new KnowledgeChunk { Id = id, Text = $"text {i}", Embedding = new[] { 1f, 0f } });
            (await RowsAsync<KnowledgeChunkProps>(id)).Should().Be(1, $"round {i}");
            await store.DeleteAsync(id);
        }

        await store.UpsertAsync(new KnowledgeChunk { Id = id, Text = "last", Embedding = new[] { 1f, 0f } });
        var rows = await _fx.Redb.Query<KnowledgeChunkProps>()
            .WhereRedb(o => o.ValueUnique == RedbUniqueKey.Normalize(id))
            .ToListAsync();
        rows.Should().ContainSingle().Which.note.Should().Contain("last");
    }

    [Fact]
    public async Task Knowledge_UpsertAndDelete_InTwoScopes_LeaveOneRowAtMost()
    {
        var id = NewKey("rekey-chunk-race");

        await RaceAsync(async ctx =>
        {
            var store = new RedbKnowledgeStore(ctx);
            for (var i = 0; i < RaceRounds; i++)
            {
                await store.UpsertAsync(new KnowledgeChunk { Id = id, Text = $"text {i}", Embedding = new[] { 1f, 0f } });
                await store.DeleteAsync(id);
            }
        });

        (await RowsAsync<KnowledgeChunkProps>(id)).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task Knowledge_UpsertManyAndDelete_InTwoScopes_LeaveOneRowAtMost()
    {
        var id = NewKey("rekey-chunks-race");

        await RaceAsync(async ctx =>
        {
            var store = new RedbKnowledgeStore(ctx);
            for (var i = 0; i < RaceRounds; i++)
            {
                await store.UpsertManyAsync([new KnowledgeChunk { Id = id, Text = $"text {i}", Embedding = new[] { 1f, 0f } }]);
                await store.DeleteAsync(id);
            }
        });

        (await RowsAsync<KnowledgeChunkProps>(id)).Should().BeLessThanOrEqualTo(1);
    }

    // Cost budget

    [Fact]
    public async Task CostBudget_ResetThenAdd_StartsANewPeriodEveryTime()
    {
        var conversation = NewKey("rekey-budget");
        var store = new RedbCostBudgetStore(_fx.RouteContext);

        for (var i = 0; i < Rounds; i++)
        {
            (await store.AddAsync(conversation, new AgentUsage(10, 5, 0.01m))).Should().Be(new AgentUsage(10, 5, 0.01m),
                $"round {i}: the budget was reset before");
            await store.ResetAsync(conversation);
        }

        (await store.AddAsync(conversation, new AgentUsage(1, 1, 0.001m))).Should().Be(new AgentUsage(1, 1, 0.001m));
        (await RowsAsync<CostBudgetProps>(conversation)).Should().Be(1);
    }

    [Fact]
    public async Task CostBudget_AddAndReset_InTwoScopes_LeaveOneRowAtMost()
    {
        var conversation = NewKey("rekey-budget-race");

        await RaceAsync(async ctx =>
        {
            var store = new RedbCostBudgetStore(ctx);
            for (var i = 0; i < RaceRounds; i++)
            {
                await store.AddAsync(conversation, new AgentUsage(1, 1, 0.001m));
                await store.ResetAsync(conversation);
            }
        });

        (await RowsAsync<CostBudgetProps>(conversation)).Should().BeLessThanOrEqualTo(1);
    }
}
