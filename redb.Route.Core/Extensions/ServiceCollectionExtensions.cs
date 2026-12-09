using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using redb.Route.Abstractions;
using redb.Route.Core;
using redb.Route.Extensions;
using redb.Route.RedbCore.Repositories;
using redb.Route.RedbCore.Sql;

namespace redb.Route.RedbCore;

/// <summary>
/// Extension methods for registering the redb.Route.Core bridge in a DI container.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the redb.Route ↔ redb.Core bridge services.
    /// Optionally configures <see cref="RedbIdempotentRepository"/> as the
    /// <see cref="IIdempotentRepository"/> implementation.
    /// Registers the <c>sql:</c> data source <c>redb</c> (<see cref="RedbSqlConnectionFactory"/>) on the route context.
    /// <example>
    /// <code>
    /// services.AddRedbRoute(route =&gt;
    /// {
    ///     route.Services.AddRedbRouteCore(core =&gt;
    ///     {
    ///         core.UseIdempotentRepository(o =&gt; o.Ttl = TimeSpan.FromDays(7));
    ///     });
    ///     route.AddRouteBuilder&lt;MyRoutes&gt;();
    /// });
    /// </code>
    /// </example>
    /// </summary>
    public static IServiceCollection AddRedbRouteCore(
        this IServiceCollection services,
        Action<RedbCoreConfigurationBuilder>? configure = null)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRouteContextConfigurator, RedbSqlDataSourceConfigurator>());
        var builder = new RedbCoreConfigurationBuilder(services);
        configure?.Invoke(builder);
        return services;
    }
}

/// <summary>Registers the <c>sql:</c> data source <c>redb</c> on the context the host starts.</summary>
internal sealed class RedbSqlDataSourceConfigurator : IRouteContextConfigurator
{
    public void Configure(RouteContext context) => context.AddRedbSqlDataSource();
}

/// <summary>
/// Fluent builder for configuring the redb.Route.Core bridge.
/// </summary>
public sealed class RedbCoreConfigurationBuilder
{
    private readonly IServiceCollection _services;

    internal RedbCoreConfigurationBuilder(IServiceCollection services) => _services = services;

    /// <summary>The service collection.</summary>
    public IServiceCollection Services => _services;

    /// <summary>
    /// Registers <see cref="RedbIdempotentRepository"/> as <see cref="IIdempotentRepository"/>.
    /// Requires <c>IRedbService</c> to be registered (via <c>AddRedb()</c> or <c>AddRedbPro()</c>).
    /// </summary>
    /// <param name="configure">Configure processor name and TTL.</param>
    public RedbCoreConfigurationBuilder UseIdempotentRepository(
        Action<RedbIdempotentOptions>? configure = null)
    {
        var options = new RedbIdempotentOptions();
        configure?.Invoke(options);

        _services.AddSingleton(options);
        _services.AddSingleton<IIdempotentRepository, RedbIdempotentRepository>();

        return this;
    }
}
