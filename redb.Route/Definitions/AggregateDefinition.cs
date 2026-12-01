using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Processors;

namespace redb.Route.Definitions;

/// <summary>
/// Scope-opener definition for the Aggregator EIP.
/// Collects exchanges sharing the same correlation key, merges them via the aggregation strategy,
/// and forwards the completed aggregate to the body pipeline when the completion predicate is satisfied.
/// Inherits the leaf DSL from <see cref="RouteDefinitionBase{TSelf}"/>;
/// child steps build the <em>target</em> pipeline executed on completed aggregates.
/// Close with <see cref="EndAggregate"/>.
/// </summary>
public class AggregateDefinition : RouteDefinitionBase<AggregateDefinition>, IRouteScope
{
    private readonly Func<IExchange, string> _correlationKey;
    private readonly Func<IExchange, IExchange, IExchange> _aggregationStrategy;
    private readonly Func<IExchange, bool> _completionPredicate;

    internal AggregateDefinition(
        Func<IExchange, string> correlationKey,
        Func<IExchange, IExchange, IExchange> aggregationStrategy,
        Func<IExchange, bool> completionPredicate)
    {
        _correlationKey = correlationKey ?? throw new ArgumentNullException(nameof(correlationKey));
        _aggregationStrategy = aggregationStrategy ?? throw new ArgumentNullException(nameof(aggregationStrategy));
        _completionPredicate = completionPredicate ?? throw new ArgumentNullException(nameof(completionPredicate));
    }

    // ── Navigation ─────────────────────────────────────────────────────────────

    /// <summary>Closes the Aggregate scope and returns the parent route definition.</summary>
    public IRouteDefinition EndAggregate()
        => (IRouteDefinition)(Parent ?? throw new InvalidOperationException(
            "EndAggregate() called without a parent route."));

    /// <inheritdoc cref="IRouteScope.End"/>
    public IRouteDefinition End() => EndAggregate();

    /// <summary>
    /// Optional inactivity timeout (Apache Camel <c>completionTimeout</c>): a group that receives
    /// nothing for this long completes with what it has. Set by the string-overload sugar
    /// (Route-XML Ф1.3); null keeps the predicate-only behaviour.
    /// </summary>
    public TimeSpan? CompletionTimeout { get; internal set; }

    /// <summary>
    /// Optional Apache Camel <c>completionSize</c>: a group completes once it has combined this many exchanges. Set by
    /// the string-overload sugar; null keeps the predicate-only behaviour.
    /// </summary>
    public int? CompletionSize { get; internal set; }

    /// <summary>
    /// Apache Camel <c>forceCompletionOnStop</c>: a group still open when the context stops completes with what it has,
    /// once the consumers have stopped and while the producers are still alive. Without it an open group is dropped on
    /// stop, with a warning naming how many.
    /// </summary>
    internal bool? ForceCompletionOnStopEnabled { get; private set; }

    /// <summary>Completes the open groups when the context stops (Apache Camel <c>forceCompletionOnStop</c>).</summary>
    public AggregateDefinition ForceCompletionOnStop(bool value = true)
    {
        ForceCompletionOnStopEnabled = value;
        return this;
    }

    // ── IProcessorDefinition ───────────────────────────────────────────────────

    /// <inheritdoc />
    public override IProcessor CreateProcessor(IRouteContext context)
    {
        IProcessor target = NodePipeline.Body(context, Outputs);
        return new AggregatorProcessor(_correlationKey, _aggregationStrategy, _completionPredicate, target, CompletionTimeout)
        {
            CompletionSize = CompletionSize,
            ForceCompletionOnStop = ForceCompletionOnStopEnabled == true,
            Logger = context.GetService<ILoggerFactory>()?.CreateLogger<AggregatorProcessor>(),
            // A group completed by the timeout or on stop runs after its exchanges left the route's error wrappers.
            DetachedTarget = (context as Core.RouteContext)?.DetachedErrorScope?.WrapDetached(target),
        };
    }
}
