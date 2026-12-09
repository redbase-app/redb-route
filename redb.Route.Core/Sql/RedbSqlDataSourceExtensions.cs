using redb.Route.Abstractions;

namespace redb.Route.RedbCore.Sql;

/// <summary>Registers the <c>sql:</c> data source <c>redb</c> (<see cref="RedbSqlConnectionFactory"/>) on a route context.</summary>
public static class RedbSqlDataSourceExtensions
{
    /// <summary>
    /// Registers <see cref="RedbSqlConnectionFactory"/> under <c>redb</c>, so <c>sql:</c> steps take
    /// <c>dataSource=redb</c> and <c>dataSource=redb:&lt;name&gt;</c>. Does nothing when an object is already registered
    /// under that name. <c>AddRedbRouteCore</c> calls it for the contexts it configures.
    /// </summary>
    /// <param name="context">Route context.</param>
    public static IRouteContext AddRedbSqlDataSource(this IRouteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetFromRegistry<object>(RedbSqlConnectionFactory.DataSourceName) is null)
            context.AddToRegistry(RedbSqlConnectionFactory.DataSourceName, new RedbSqlConnectionFactory(context));
        return context;
    }
}
