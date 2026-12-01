using System.Collections.Concurrent;
using System.Transactions;
using AwesomeAssertions;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Transactions;

namespace redb.Route.Tests.Processors;

/// <summary>
/// A parallel scatter-gather or recipient list inside <c>.Transacted()</c> follows the rule of every parallel fan-out
/// (<see cref="ParallelTransactionIsolationTests"/> for Multicast and Split): each branch runs under a dependent clone
/// of the route's transaction, never the transaction itself, and a branch that fails rolls the whole block back, in
/// best-effort mode too, so the deferred sends of the other branches never go out.
/// </summary>
public sealed class ParallelFanOutTransactionTests
{
    private sealed record Seen(Transaction? Transaction, string Kind);

    /// <summary>
    /// Runs a transacted <c>direct:in</c> whose fan-out sends to two <c>direct:branch</c> routes held in flight together.
    /// </summary>
    private static async Task<(Transaction? Parent, Seen[] Branches)> RunConcurrent(
        Func<IRouteDefinition, IRouteDefinition> fanOut)
    {
        await using var ctx = new RouteContext("fanout-tx-" + Guid.NewGuid().ToString("N"));
        var seen = new ConcurrentQueue<Seen>();
        Transaction? parent = null;
        using var bothIn = new CountdownEvent(2);
        ctx.AddRoutes(r =>
        {
            fanOut(r.From("direct:in").Transacted().Process(_ => parent = Transaction.Current)).EndTransaction();
            r.From("direct:branch").Process(async (_, ct) =>
            {
                var current = Transaction.Current;
                seen.Enqueue(new Seen(current, current?.GetType().Name ?? "(none)"));
                bothIn.Signal();
                // Both branches are inside their step at once: the fan-out really runs them in parallel.
                await Task.Run(() => bothIn.Wait(TimeSpan.FromSeconds(10)), ct);
            });
        });
        await ctx.Start();
        using var producer = new ProducerTemplate(ctx);
        producer.Start();

        await producer.SendAsync("direct:in", "x");

        return (parent, seen.ToArray());
    }

    private static void EachBranchUnderADependentClone(Transaction? parent, Seen[] branches)
    {
        parent.Should().NotBeNull();
        branches.Should().HaveCount(2);
        branches.Should().OnlyContain(b => b.Kind == nameof(DependentTransaction),
            "concurrent branches never share one Transaction.Current");
        branches.Should().OnlyContain(b => !ReferenceEquals(b.Transaction, parent));
    }

    [Fact]
    public async Task Parallel_scatter_gather_branches_run_under_dependent_clones()
    {
        var (parent, branches) = await RunConcurrent(r => r.ScatterGather(sg => sg
            .Recipients("direct:branch", "direct:branch")
            .AggregationStrategy((a, b) => b)
            .ParallelProcessing()));

        EachBranchUnderADependentClone(parent, branches);
    }

    [Fact]
    public async Task Parallel_recipient_list_branches_run_under_dependent_clones()
    {
        var (parent, branches) = await RunConcurrent(r =>
            r.RecipientList(_ => ["direct:branch", "direct:branch"], parallelProcessing: true));

        EachBranchUnderADependentClone(parent, branches);
    }

    /// <summary>
    /// A transacted <c>direct:in</c> fanning out in best-effort mode to <c>direct:ok</c>, which defers a send to the block,
    /// and <c>direct:fail</c>, which throws. Returns whether the deferred send went out, the outcome of the route's
    /// transaction and what the caller saw.
    /// </summary>
    private static async Task<(bool Sent, TransactionStatus? Outcome, Exception? Failure)> RunWithAFailedBranch(
        Func<IRouteDefinition, IRouteDefinition> fanOut)
    {
        await using var ctx = new RouteContext("fanout-tx-" + Guid.NewGuid().ToString("N"));
        var sent = false;
        TransactionStatus? outcome = null;
        ctx.AddRoutes(r =>
        {
            fanOut(r.From("direct:in").Transacted().Process(_ =>
                Transaction.Current!.TransactionCompleted += (_, e) => outcome = e.Transaction!.TransactionInformation.Status))
                .EndTransaction();
            r.From("direct:ok").Process(ex =>
                TransactedActions.RegisterSend(ex, "ok-send", _ => { sent = true; return Task.CompletedTask; }, "test"));
            r.From("direct:fail").Process(_ => throw new InvalidOperationException("branch failed"));
        });
        await ctx.Start();
        using var producer = new ProducerTemplate(ctx);
        producer.Start();

        Exception? failure = null;
        try
        {
            await producer.SendAsync("direct:in", "x");
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        return (sent, outcome, failure);
    }

    [Fact]
    public async Task A_failed_scatter_gather_branch_rolls_the_block_back_in_best_effort_mode()
    {
        var (sent, outcome, failure) = await RunWithAFailedBranch(r => r.ScatterGather(sg => sg
            .Recipients("direct:ok", "direct:fail")
            .AggregationStrategy((a, b) => b)
            .ParallelProcessing()
            .StopOnException(false)));

        sent.Should().BeFalse("the deferred send of the branch that succeeded is dropped with the block");
        outcome.Should().Be(TransactionStatus.Aborted);
        failure.Should().NotBeNull("the block could not commit");
    }

    [Fact]
    public async Task A_sequential_fan_out_in_best_effort_mode_still_commits_after_a_failed_branch()
    {
        // UPGRADING's way back to the old outcome: sequential branches run on the route's transaction and are not isolated.
        var (sgSent, sgOutcome, sgFailure) = await RunWithAFailedBranch(r => r.ScatterGather(sg => sg
            .Recipients("direct:ok", "direct:fail")
            .AggregationStrategy((a, b) => b)
            .ParallelProcessing(false)
            .StopOnException(false)));
        var (rlSent, rlOutcome, rlFailure) = await RunWithAFailedBranch(r =>
            r.RecipientList(_ => ["direct:ok", "direct:fail"], parallelProcessing: false, stopOnException: false));

        (sgSent, sgOutcome, sgFailure).Should().Be((true, TransactionStatus.Committed, (Exception?)null));
        (rlSent, rlOutcome, rlFailure).Should().Be((true, TransactionStatus.Committed, (Exception?)null));
    }

    [Fact]
    public async Task A_failed_recipient_list_branch_rolls_the_block_back_in_best_effort_mode()
    {
        var (sent, outcome, failure) = await RunWithAFailedBranch(r =>
            r.RecipientList(_ => ["direct:ok", "direct:fail"], parallelProcessing: true, stopOnException: false));

        sent.Should().BeFalse("the deferred send of the branch that succeeded is dropped with the block");
        outcome.Should().Be(TransactionStatus.Aborted);
        failure.Should().NotBeNull("the block could not commit");
    }
}
