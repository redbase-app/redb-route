using System.Reflection;
using Microsoft.Extensions.Logging;
using redb.Route.Abstractions;
using redb.Route.Components;

namespace redb.Route.Extensions;

/// <summary>
/// Extension methods for <see cref="IRouteContext"/> — component auto-discovery and convenience helpers.
/// </summary>
public static class RouteContextExtensions
{
    /// <summary>
    /// Resolves a service the context was given, looking in both places it can live: the services
    /// set on the context itself (<c>AddService</c>, or a constructor argument), then the DI
    /// container behind <see cref="IRouteContext.GetServiceProvider"/>. Returns <c>null</c> when
    /// neither holds one — the caller decides whether that is a default, its own instance, or a
    /// refusal.
    /// <para>
    /// This is the shape a component needs when the host builds it by scanning: nothing can be
    /// injected through its constructor, so the one shared instance is looked up instead. Having it
    /// in one place keeps the two sources in one order everywhere — the metrics subscriber, the
    /// template options and the shared HTTP host all resolve through it.
    /// </para>
    /// </summary>
    /// <typeparam name="T">Service type.</typeparam>
    /// <param name="context">Route context; a null context resolves to null.</param>
    public static T? Resolve<T>(this IRouteContext? context) where T : class
        => context?.GetService<T>()
           ?? context?.GetServiceProvider()?.GetService(typeof(T)) as T;

    /// <summary>
    /// The stream cache options in force for <paramref name="context"/>: a registered
    /// <see cref="Configuration.StreamCacheOptions"/> service, else the engine's
    /// <see cref="Configuration.RouteEngineOptions.StreamCaching"/>, else the defaults. The <c>.StreamCaching()</c> step
    /// resolves them the same way; a connector that spools through <see cref="Core.StreamCache"/> takes them from here.
    /// </summary>
    /// <param name="context">Route context; <c>null</c> gives the defaults.</param>
    public static Configuration.StreamCacheOptions GetStreamCacheOptions(this IRouteContext? context)
        => context?.GetService<Configuration.StreamCacheOptions>()
           ?? (context as Core.RouteContext)?.StreamCacheOptions
           ?? new Configuration.StreamCacheOptions();

    /// <summary>
    /// The attachment options in force for <paramref name="context"/>: the engine's
    /// <see cref="Configuration.RouteEngineOptions.Attachments"/>, the defaults without a context. There is no second
    /// source (no separately registered service), so <c>RedbRoute:Attachments:MaxReplayableBytes</c> means the same for
    /// the checkpoint and for the Tsak DLQ.
    /// </summary>
    /// <param name="context">Route context; <c>null</c> gives the defaults.</param>
    public static Configuration.AttachmentOptions GetAttachmentOptions(this IRouteContext? context)
        => (context as Core.RouteContext)?.AttachmentOptions ?? new Configuration.AttachmentOptions();

    /// <summary>
    /// Resolves a named object from the context registry and FAILS LOUD when nothing is
    /// registered under the name. A typo in <c>connectionFactory=…</c> must never silently
    /// fall back to URI parameters or defaults — a working configuration and a
    /// misconfiguration must be distinguishable (Ф11 волна Ж, Ж-1). A null context (no
    /// registry at all) fails the same way.
    /// </summary>
    /// <typeparam name="T">Expected registered type.</typeparam>
    /// <param name="context">Route context (may be null — still a loud failure).</param>
    /// <param name="name">Registry name the endpoint referenced.</param>
    public static T GetRequiredFromRegistry<T>(this IRouteContext? context, string name)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return context?.GetFromRegistry<T>(name)
               ?? throw new InvalidOperationException(
                   $"'{name}' is not registered in the context registry (expected {typeof(T).Name}). " +
                   "Register it with AddToRegistry(name, ...) before Start().");
    }

    /// <summary>
    /// Scans the specified assemblies for concrete <see cref="IComponent"/> implementations
    /// and registers any that are not already present in the context.
    /// A component is created with a public constructor callable without arguments: none at all, or only optional ones,
    /// called with their defaults (the rule the XML catalog follows too). A component without one, or whose constructor
    /// throws, is left out with a warning naming it; register it with <c>AddComponent</c>.
    /// </summary>
    /// <param name="context">The route context to register components in.</param>
    /// <param name="assemblies">One or more assemblies to scan.</param>
    /// <returns>The context (for fluent chaining).</returns>
    public static IRouteContext AddComponents(this IRouteContext context, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(context);

        var logger = context.GetService<ILoggerFactory>()?.CreateLogger("redb.Route.AddComponents");

        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some types may fail to load (missing deps); use whatever loaded successfully
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }

            var components = ComponentConstruction.Create(types, (type, reason) => logger?.LogWarning(
                "AddComponents: {Type} is not registered: {Reason}; register it with AddComponent", type.FullName, reason));

            foreach (var component in components)
            {
                if (context.HasComponent(component.Scheme))
                    continue;

                context.AddComponent(component);
            }
        }

        return context;
    }

    /// <summary>
    /// Registers a <c>${prefix.rest}</c> resolver for the expressions of this context only (<paramref name="prefix"/>
    /// ends with a dot). It lives with the context: no unregistering when the context goes, and an unloaded module's
    /// delegate stays nowhere. It is consulted before the process-wide resolvers of
    /// <see cref="Expressions.ExpressionResolver.RegisterPrefixResolver"/>.
    /// </summary>
    public static IRouteContext RegisterPrefixResolver(this IRouteContext context, string prefix,
        Func<IExchange, string, object?> resolver)
    {
        Expressions.ExpressionPrefixResolvers.For(context).Register(prefix, resolver);
        return context;
    }
}
