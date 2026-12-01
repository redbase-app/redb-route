using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Predicates;
using redb.Route.Processors;

namespace redb.Route.Definitions;

/// <summary>
/// Scope-opener definition for route-level exception handling.
/// Wraps the child pipeline with an <see cref="OnExceptionProcessor"/> that
/// retries, handles, or continues on the configured exception types.
/// Configure redelivery settings with <see cref="RedeliveryPolicy(Definitions.RedeliveryPolicy)"/>,
/// <see cref="MaximumRedeliveries"/>, etc., then close with <see cref="EndOnException"/> or
/// <see cref="IRouteScope.End"/>. Inherits the leaf DSL from <see cref="RouteDefinitionBase{TSelf}"/>;
/// child steps build the handler body.
/// </summary>
public class OnExceptionDefinition : RouteDefinitionBase<OnExceptionDefinition>, IRouteScope
{
    private readonly List<Type> _exceptionTypes;
    private int _maxRedeliveries;
    private TimeSpan? _redeliveryDelay;
    private double _backoffMultiplier = 1.0;
    private bool _useExponentialBackoff;
    private bool _handled;
    private bool _continued;

    // ── Public properties for test/inspection ─────────────────────────────────

    /// <summary>Exception types this handler applies to.</summary>
    public IReadOnlyList<Type> ExceptionTypes => _exceptionTypes;

    /// <summary>Maximum number of redelivery (retry) attempts.</summary>
    public int MaxRedeliveries => _maxRedeliveries;

    /// <summary>Delay between retry attempts (null = default 1 second). Inspection accessor.</summary>
    public TimeSpan? RedeliveryDelayValue => _redeliveryDelay;

    /// <summary>Backoff multiplier applied to the delay after each retry.</summary>
    public double BackoffMultiplierValue => _backoffMultiplier;

    /// <summary>Whether exponential backoff is enabled.</summary>
    public bool UseExponentialBackoffValue => _useExponentialBackoff;

    /// <summary>Whether the exception is marked as handled (suppresses propagation).</summary>
    public bool IsHandled => _handled;

    /// <summary>Whether exchange processing continues after the handler runs.</summary>
    public bool IsContinued => _continued;

    internal OnExceptionDefinition(IEnumerable<Type> exceptionTypes)
    {
        _exceptionTypes = [.. exceptionTypes];
    }

    // ── Configuration ─────────────────────────────────────────────────────────

    /// <summary>Applies all settings from a pre-built <see cref="Definitions.RedeliveryPolicy"/>.</summary>
    public OnExceptionDefinition RedeliveryPolicy(RedeliveryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _maxRedeliveries = policy.MaximumRedeliveries;
        _redeliveryDelay = policy.RedeliveryDelay;
        _backoffMultiplier = policy.BackOffMultiplier;
        _useExponentialBackoff = policy.UseExponentialBackOff;
        return this;
    }

    /// <summary>Sets the maximum number of redelivery attempts.</summary>
    public OnExceptionDefinition MaximumRedeliveries(int count)
    {
        _maxRedeliveries = count;
        return this;
    }

    /// <summary>Marks the exception as handled (suppresses further propagation).</summary>
    public OnExceptionDefinition Handled(bool value = true)
    {
        _handled = value;
        return this;
    }

    /// <summary>
    /// Suppresses the failure and picks the route up at the step after the one that failed (Apache Camel's
    /// <c>continued(true)</c>), where <see cref="Handled"/> ends the route where it failed. A step inside a scope
    /// resumes that scope first and then the steps after it; work a transaction rolled back is not replayed, and routing
    /// picks up after the block. A failure among the resumed steps is matched against the handlers anew, but not
    /// redelivered: a redelivery re-runs the route from its first step.
    /// </summary>
    public OnExceptionDefinition Continued(bool value = true)
    {
        _continued = value;
        return this;
    }

    /// <summary>Sets the delay between retry attempts.</summary>
    public OnExceptionDefinition RedeliveryDelay(TimeSpan delay)
    {
        _redeliveryDelay = delay;
        return this;
    }

    /// <summary>Sets the backoff multiplier applied to the delay after each retry.</summary>
    public OnExceptionDefinition BackOffMultiplier(double multiplier)
    {
        _backoffMultiplier = multiplier;
        return this;
    }

    /// <summary>Enables (or disables) exponential backoff between retries.</summary>
    public OnExceptionDefinition UseExponentialBackOff(bool value = true)
    {
        _useExponentialBackoff = value;
        return this;
    }

    /// <summary>Apache Camel alias for <see cref="BackOffMultiplier(double)"/>.</summary>
    public OnExceptionDefinition BackoffMultiplier(double multiplier) => BackOffMultiplier(multiplier);

    /// <summary>Apache Camel alias for <see cref="UseExponentialBackOff(bool)"/>.</summary>
    public OnExceptionDefinition UseExponentialBackoff(bool value = true) => UseExponentialBackOff(value);

    /// <summary>Marks that the original (pre-exception) body should be restored for the handler.</summary>
    public OnExceptionDefinition UseOriginalBody()
    {
        _useOriginalBody = true;
        return this;
    }
    private bool _useOriginalBody;
    /// <summary>Whether the original body restoration is enabled.</summary>
    public bool IsUseOriginalBody => _useOriginalBody;

    /// <summary>Conditional predicate — only handle when predicate returns true.</summary>
    public OnExceptionDefinition OnWhen(Func<IExchange, bool> predicate)
    {
        _onWhen = predicate ?? throw new ArgumentNullException(nameof(predicate));
        return this;
    }
    /// <summary>
    /// Conditional predicate written as a route expression, the spelling a declarative route
    /// needs (<c>${header.retryable} == 'true'</c>) — the string form
    /// <see cref="InterceptDefinition.When(string)"/> already takes.
    /// </summary>
    public OnExceptionDefinition OnWhen(string condition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(condition);
        var predicate = PredicateFactory.FromString(condition);
        return OnWhen(predicate.Matches);
    }
    /// <summary>Conditional predicate as an <see cref="IPredicate"/> (<c>Header("retryable").isEqualTo("true")</c>).</summary>
    public OnExceptionDefinition OnWhen(IPredicate predicate)
        => OnWhen((predicate ?? throw new ArgumentNullException(nameof(predicate))).Matches);
    private Func<IExchange, bool>? _onWhen;
    /// <summary>Optional predicate gating handler activation.</summary>
    public Func<IExchange, bool>? OnWhenPredicate => _onWhen;

    /// <summary>Retry while the predicate returns true.</summary>
    public OnExceptionDefinition RetryWhile(Func<IExchange, bool> predicate)
    {
        _retryWhile = predicate ?? throw new ArgumentNullException(nameof(predicate));
        return this;
    }

    /// <summary>Retry while the route expression holds — the string form of <see cref="RetryWhile(Func{IExchange, bool})"/>.</summary>
    public OnExceptionDefinition RetryWhile(string condition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(condition);
        var predicate = PredicateFactory.FromString(condition);
        return RetryWhile(predicate.Matches);
    }
    /// <summary>Retry while the <see cref="IPredicate"/> holds.</summary>
    public OnExceptionDefinition RetryWhile(IPredicate predicate)
        => RetryWhile((predicate ?? throw new ArgumentNullException(nameof(predicate))).Matches);
    private Func<IExchange, bool>? _retryWhile;
    /// <summary>Optional predicate controlling retry continuation.</summary>
    public Func<IExchange, bool>? RetryWhilePredicate => _retryWhile;

    /// <summary>Callback invoked when the handler itself fails.</summary>
    public OnExceptionDefinition OnPrepareFailure(Action<IExchange> action)
    {
        _onPrepareFailure = action ?? throw new ArgumentNullException(nameof(action));
        return this;
    }
    private Action<IExchange>? _onPrepareFailure;
    /// <summary>Optional pre-failure callback.</summary>
    public Action<IExchange>? OnPrepareFailureAction => _onPrepareFailure;

    /// <summary>
    /// Processor invoked before the handler runs, once the redeliveries are exhausted (Apache Camel's
    /// <c>onPrepareFailure</c>, which takes a Processor too). The markup form of a route can only name a processor —
    /// a bean from the registry — so the callbacks take one beside the delegate.
    /// </summary>
    public OnExceptionDefinition OnPrepareFailure(IProcessor processor)
    {
        _onPrepareFailureProcessor = processor ?? throw new ArgumentNullException(nameof(processor));
        return this;
    }
    private IProcessor? _onPrepareFailureProcessor;
    /// <summary>Optional pre-failure processor.</summary>
    public IProcessor? OnPrepareFailureProcessor => _onPrepareFailureProcessor;

    /// <summary>Callback invoked on each redelivery attempt.</summary>
    public OnExceptionDefinition OnRedelivery(Action<IExchange> action)
    {
        _onRedelivery = action ?? throw new ArgumentNullException(nameof(action));
        return this;
    }
    private Action<IExchange>? _onRedelivery;
    /// <summary>Optional redelivery callback.</summary>
    public Action<IExchange>? OnRedeliveryAction => _onRedelivery;

    /// <summary>Processor invoked before each redelivery attempt (Apache Camel's <c>onRedelivery</c>).</summary>
    public OnExceptionDefinition OnRedelivery(IProcessor processor)
    {
        _onRedeliveryProcessor = processor ?? throw new ArgumentNullException(nameof(processor));
        return this;
    }
    private IProcessor? _onRedeliveryProcessor;
    /// <summary>Optional redelivery processor.</summary>
    public IProcessor? OnRedeliveryProcessor => _onRedeliveryProcessor;

    /// <summary>Callback invoked when the exception occurs (before any retry).</summary>
    public OnExceptionDefinition OnExceptionOccurred(Action<IExchange> action)
    {
        _onExceptionOccurred = action ?? throw new ArgumentNullException(nameof(action));
        return this;
    }
    private Action<IExchange>? _onExceptionOccurred;
    /// <summary>Optional exception-occurred callback.</summary>
    public Action<IExchange>? OnExceptionOccurredAction => _onExceptionOccurred;

    /// <summary>
    /// Processor invoked every time the exception occurs, before any retry (Apache Camel's <c>onExceptionOccurred</c>).
    /// </summary>
    public OnExceptionDefinition OnExceptionOccurred(IProcessor processor)
    {
        _onExceptionOccurredProcessor = processor ?? throw new ArgumentNullException(nameof(processor));
        return this;
    }
    private IProcessor? _onExceptionOccurredProcessor;
    /// <summary>Optional exception-occurred processor.</summary>
    public IProcessor? OnExceptionOccurredProcessor => _onExceptionOccurredProcessor;

    /// <summary>Log level used for retry-attempt log entries.</summary>
    public OnExceptionDefinition RetryAttemptedLogLevel(LogLevel level)
    {
        _retryAttemptedLogLevel = level;
        return this;
    }
    private LogLevel _retryAttemptedLogLevel = LogLevel.Debug;
    /// <summary>Log level for retry-attempt log entries (default Debug).</summary>
    public LogLevel RetryAttemptedLogLevelValue => _retryAttemptedLogLevel;

    /// <summary>Log level used when retries are exhausted.</summary>
    public OnExceptionDefinition RetriesExhaustedLogLevel(LogLevel level)
    {
        _retriesExhaustedLogLevel = level;
        return this;
    }
    private LogLevel _retriesExhaustedLogLevel = LogLevel.Error;
    /// <summary>Log level used when retries are exhausted (default Error).</summary>
    public LogLevel RetriesExhaustedLogLevelValue => _retriesExhaustedLogLevel;

    /// <summary>Whether to include the full stack trace in retry log messages (default: true).</summary>
    public OnExceptionDefinition LogStackTrace(bool value = true)
    {
        _logStackTrace = value;
        return this;
    }
    private bool _logStackTrace = true;
    /// <summary>Current LogStackTrace value (default true).</summary>
    public bool LogStackTraceValue => _logStackTrace;

    /// <summary>Whether to emit a log entry when retries are exhausted (default: true).</summary>
    public OnExceptionDefinition LogExhausted(bool value = true)
    {
        _logExhausted = value;
        return this;
    }
    private bool _logExhausted = true;
    /// <summary>Current LogExhausted value (default true).</summary>
    public bool LogExhaustedValue => _logExhausted;

    /// <summary>Whether the exhausted-failure log entry is written for a failure the handler handled (default: false, as in Camel).</summary>
    public OnExceptionDefinition LogHandled(bool value = true)
    {
        _logHandled = value;
        return this;
    }
    private bool _logHandled;
    /// <summary>Current LogHandled value (default false).</summary>
    public bool LogHandledValue => _logHandled;

    /// <summary>Whether the exhausted-failure log entry is written for a failure the handler continued (default: false, as in Camel).</summary>
    public OnExceptionDefinition LogContinued(bool value = true)
    {
        _logContinued = value;
        return this;
    }
    private bool _logContinued;
    /// <summary>Current LogContinued value (default false).</summary>
    public bool LogContinuedValue => _logContinued;

    // ── Navigation ─────────────────────────────────────────────────────────────

    /// <summary>Closes this OnException scope and returns the parent route definition.</summary>
    public IRouteDefinition EndOnException()
        => (IRouteDefinition)(Parent ?? throw new InvalidOperationException(
            "EndOnException() called without a parent route."));

    /// <inheritdoc cref="IRouteScope.End"/>
    public IRouteDefinition End() => EndOnException();

    // ── IProcessorDefinition ──────────────────────────────────────────────────

    /// <summary>
    /// Whether this definition was hoisted by <see cref="RouteDefinition.CreateProcessor"/>
    /// to wrap the route body (Camel parity: OnException is route-scoped regardless of
    /// where it is declared, including inside nested scopes).
    /// </summary>
    internal bool IsHoisted { get; private set; }

    /// <summary>Marks this definition as hoisted by the route compiler.</summary>
    internal void MarkHoisted() => IsHoisted = true;

    /// <inheritdoc />
    /// <remarks>
    /// OnException is compiled exclusively through the hoisting pass in
    /// <see cref="RouteDefinition.CreateProcessor"/>, which calls <see cref="WrapBody"/>.
    /// When hoisted, the declaration site compiles to a pass-through no-op.
    /// When NOT hoisted (e.g., declared inside a Catch/Finally block or another
    /// OnException handler pipeline — placements that the route compiler does not
    /// hoist), this throws instead of silently emitting the handler chain as an
    /// inline pipeline step, which would corrupt every passing exchange.
    /// </remarks>
    public override IProcessor CreateProcessor(IRouteContext context)
    {
        if (IsHoisted)
            return new DelegateProcessor(_ => { });

        throw new InvalidOperationException(
            "OnException is route-scoped and is compiled via RouteDefinition hoisting. " +
            "This OnException block was declared at a location the route compiler cannot hoist " +
            "(e.g., inside a Catch/Finally block or another exception handler pipeline). " +
            "Declare OnException in the route body (any scope) or at the RouteBuilder level.");
    }

    /// <summary>
    /// Wraps the supplied <paramref name="body"/> processor with one <see cref="OnExceptionProcessor"/> for all of
    /// <paramref name="handlers"/>, each with its own pipeline of child <see cref="ProcessorDefinition.Outputs"/>.
    /// Used for a route compiled outside a <see cref="RouteContext"/>; the route compiler of a context goes through
    /// the route's <see cref="Core.RouteErrorScope"/>, which compiles a handler once and reuses it.
    /// </summary>
    internal static IProcessor WrapBody(IProcessor body, IReadOnlyList<OnExceptionDefinition> handlers, IRouteContext context)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(context);

        var logger = context.GetService<ILoggerFactory>()?.CreateLogger<OnExceptionProcessor>();
        var scope = new OnExceptionProcessor(body, logger);
        foreach (var handler in handlers)
            handler.AddTo(scope, TryCatchDefinition.BuildPipeline(handler.Outputs, context));
        return scope;
    }

    /// <summary>
    /// The one place an <see cref="OnExceptionProcessor"/> is configured from this definition. Registers it in
    /// <paramref name="oeProc"/>, the processor of a whole scope: every exception type with
    /// <paramref name="handlerBody"/> (this definition's compiled steps) and every setting of the definition.
    /// </summary>
    internal void AddTo(OnExceptionProcessor oeProc, IProcessor handlerBody)
    {
        ArgumentNullException.ThrowIfNull(oeProc);
        ArgumentNullException.ThrowIfNull(handlerBody);

        foreach (var type in _exceptionTypes)
        {
            oeProc.Handle(type, handlerBody,
                maxRedeliveries: _maxRedeliveries,
                redeliveryDelay: _redeliveryDelay,
                backoffMultiplier: _backoffMultiplier,
                useExponentialBackoff: _useExponentialBackoff,
                handled: _handled,
                continued: _continued,
                onWhenPredicate: _onWhen,
                retryAttemptedLogLevel: _retryAttemptedLogLevel,
                retriesExhaustedLogLevel: _retriesExhaustedLogLevel,
                onExceptionOccurred: _onExceptionOccurred,
                retryWhile: _retryWhile,
                onRedelivery: _onRedelivery,
                onPrepareFailure: _onPrepareFailure,
                useOriginalBody: _useOriginalBody,
                logStackTrace: _logStackTrace,
                logExhausted: _logExhausted,
                logHandled: _logHandled,
                logContinued: _logContinued,
                onExceptionOccurredProcessor: _onExceptionOccurredProcessor,
                onRedeliveryProcessor: _onRedeliveryProcessor,
                onPrepareFailureProcessor: _onPrepareFailureProcessor);
        }
    }
}
