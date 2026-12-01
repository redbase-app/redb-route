namespace redb.Route.Abstractions;

/// <summary>
/// Represents a message exchange in the route pipeline.
/// Contains In message (always present), optional Out message (lazy),
/// exchange pattern, route-level properties, and error state.
/// Supports both C# idiomatic properties and Java-style methods.
/// </summary>
public interface IExchange : IAsyncDisposable
{
    // ── C# idiomatic API ──

    /// <summary>Primary message flowing through the pipeline. Always non-null.</summary>
    IMessage In { get; set; }

    /// <summary>
    /// Response message from request-reply or explicit .Respond().
    /// Null when InOnly (default). Lazy — not allocated until needed.
    /// </summary>
    IMessage? Out { get; set; }

    /// <summary>Current exchange pattern. Default = InOnly.</summary>
    ExchangePattern Pattern { get; set; }

    /// <summary>Whether Out is populated (non-null).</summary>
    bool HasOut => Out != null;

    /// <summary>
    /// Route-level metadata (RouteId, TRANSACT_ACTION, etc.).
    /// Does NOT travel to brokers — use In.Headers for that.
    /// </summary>
    IDictionary<string, object?> Properties { get; }

    /// <summary>Gets a property value with type conversion.</summary>
    /// <typeparam name="T">Target type for the property value.</typeparam>
    /// <param name="key">Property key.</param>
    /// <returns>
    /// The converted value; default when the property is missing or has no conversion to <typeparamref name="T"/>
    /// (as Camel's <c>getProperty(name, type)</c>).
    /// </returns>
    /// <exception cref="FormatException">The value cannot be parsed as <typeparamref name="T"/>.</exception>
    T? GetProperty<T>(string key);

    /// <summary>Current exception if processing failed.</summary>
    Exception? Exception { get; set; }

    /// <summary>Whether the current exception has been handled by error handling logic.</summary>
    bool ExceptionHandled { get; set; }

    /// <summary>Identifier of the route this exchange belongs to.</summary>
    string? RouteId { get; set; }

    /// <summary>
    /// The route context currently processing this exchange (Apache Camel's
    /// <c>exchange.getContext()</c>). <c>null</c> for an exchange that was never handed to a route.
    /// </summary>
    /// <remarks>
    /// Stamped by the route wrapper on entry and restored on exit, so inside a <c>direct:</c> or
    /// <c>vm:</c> sub-route it is the <em>inner</em> route's context — Camel's reading of
    /// "current" — and after the sub-route returns, the caller sees its own context again. This is
    /// what lets a processor reach measurements and services without capturing the context into a
    /// lambda: <c>(IEndpointStatistics)e.Context.GetEndpoint("direct:x")</c>.
    /// </remarks>
    IRouteContext? Context => null;

    /// <summary>Unique identifier of this exchange instance, generated at creation.</summary>
    string ExchangeId { get; }

    /// <summary>Whether processing of this exchange has been stopped.</summary>
    bool IsStopped { get; }

    /// <summary>Stops further processing of this exchange in the pipeline.</summary>
    void Stop();

    /// <summary>
    /// Structural copy of the exchange (In, Out, Properties containers + a fresh DI scope). The
    /// message <b>body reference and property/header values are shared</b> (shallow) — intentional
    /// and relied upon across the framework (e.g. Splitter aggregation). For an isolated deep copy
    /// use <see cref="Snapshot"/>.
    /// </summary>
    IExchange Clone();

    /// <summary>
    /// Deep, isolated snapshot for checkpoint/replay. Unlike <see cref="Clone"/> it <b>deep-copies
    /// the message body</b> (In and Out) so the captured state is frozen and immune to later
    /// in-place mutation of the payload. Properties/headers follow <see cref="Clone"/> (values
    /// shared) as they carry immutable route metadata.
    /// <para>
    /// <b>No DI scope</b> is created at capture: a snapshot is dormant data taken on every marker
    /// pass and usually never replayed, so minting a scope here would leak one per message. A
    /// snapshot that is never replayed owns nothing to dispose; a replay mints (and disposes) a
    /// scope on demand.
    /// </para>
    /// Throws <see cref="System.NotSupportedException"/> if a body cannot be safely deep-copied.
    /// </summary>
    IExchange Snapshot();

    // ── DI Scope ──

    /// <summary>
    /// Optional scoped service provider bound to this exchange's lifetime.
    /// Null when running without DI (tests, standalone). Processors can resolve
    /// scoped services (DbContext, IRedbService, etc.) from this provider.
    /// </summary>
    IServiceProvider? ServiceProvider => null;

    /// <summary>
    /// Creates a child exchange with the given message, inheriting Properties, RouteId,
    /// Pattern, and scope factory. A new DI scope is created for the child.
    /// </summary>
    IExchange CreateChild(IMessage message)
    {
        var child = Clone();
        child.In = message;
        return child;
    }

    /// <summary>
    /// Creates a child exchange that shares the parent's DI scope (no new scope).
    /// Use for sequential processing where children should reuse the same DB connection
    /// and participate in the parent's transaction.
    /// The child does NOT own the scope and will not dispose it.
    /// </summary>
    IExchange CreateLinkedChild(IMessage message) => CreateChild(message);

    /// <summary>
    /// Creates a deep copy of the exchange that shares the parent's DI scope (no new scope).
    /// Like <see cref="Clone"/> but without creating a new DI scope.
    /// Use for sequential fan-out (Multicast, ScatterGather, RecipientList) where
    /// each target should reuse the same DB connection and transaction.
    /// </summary>
    IExchange CloneLinked() => Clone();

    /// <summary>
    /// A copy that goes on as an exchange of its own, as Apache Camel's <c>ExchangeHelper.createCorrelatedCopy</c>
    /// makes one for seda, multicast, recipient list, enrich and on-completion: everything <see cref="Clone"/> copies, a
    /// new <see cref="ExchangeId"/>, and the <c>CamelCorrelationId</c> property
    /// (<see cref="ExchangePropertyKeys.CorrelationId"/>) set to this exchange's id, the immediate parent's, as in Camel.
    /// A fresh DI scope, as <see cref="Clone"/>.
    /// </summary>
    IExchange CorrelatedCopy() => throw new NotSupportedException(
        $"{GetType().Name} does not implement CorrelatedCopy: an exchange that crosses to another unit of work needs a new id.");

    /// <summary>
    /// <see cref="CorrelatedCopy"/> sharing this exchange's DI scope, as <see cref="CloneLinked"/>: for a copy processed
    /// in sequence within the caller's unit of work (a sequential multicast or recipient list).
    /// </summary>
    IExchange CorrelatedCopyLinked() => throw new NotSupportedException(
        $"{GetType().Name} does not implement CorrelatedCopyLinked: an exchange that crosses to another unit of work needs a new id.");

    /// <summary>
    /// Releases DI scopes (main scope + named __redb_scope:* entries) and the resources registered with
    /// <see cref="ExchangeResources.ReleaseWithExchange"/>, without disposing the exchange body or headers. For an exchange
    /// no route owns (a Split or Multicast branch) it also ends the unit of work, running the completions registered with
    /// <see cref="ExchangeResources.OnCompletion"/>.
    /// Call after processing to free DB connections early while keeping message data alive for aggregation.
    /// Idempotent — safe to call multiple times.
    /// </summary>
    ValueTask ReleaseScopes() => default;

    /// <summary>Disposes the exchange and its associated DI scope (if any).</summary>
    ValueTask IAsyncDisposable.DisposeAsync() => default;

    // ── Java-style API (kept forever, default interface methods) ──

    /// <summary>Java-style: returns In message.</summary>
    IMessage getIn() => In;

    /// <summary>Java-style: returns Out message.</summary>
    IMessage? getOut() => Out;

    /// <summary>Java-style: returns property value by key.</summary>
    object? getProperty(string key) => Properties.TryGetValue(key, out var v) ? v : null;

    /// <summary>Java-style: returns property value cast to <typeparamref name="T"/>.</summary>
    T? getProperty<T>(string key) => GetProperty<T>(key);

    /// <summary>Java-style: sets property value.</summary>
    void setProperty(string key, object? value) => Properties[key] = value;

    /// <summary>Java-style: returns true if route processing is stopped.</summary>
    bool isStop() => IsStopped;

    /// <summary>Java-style: stops route processing (alias for Stop).</summary>
    void RouteStop() => Stop();

    /// <summary>Java-style: deep copy (alias for Clone).</summary>
    IExchange copy() => Clone();
}
