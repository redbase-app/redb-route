using redb.Route.Abstractions;

namespace redb.Route.Sql.Connection;

/// <summary>How a <c>sql:</c> producer path takes the connection of one exchange.</summary>
internal static class SqlConnections
{
    /// <summary>
    /// The refusal of <c>outputType=StreamList</c> on a lent connection: the stream would keep a reader open on the
    /// lender's connection after the lease is given back.
    /// </summary>
    public static InvalidOperationException StreamOnLentConnection(string? dataSource)
        => new(
            $"outputType=StreamList keeps a reader open after the endpoint, and dataSource={dataSource} lends a connection " +
            "only for the time of the step: the reader would outlive the lease, on a connection that is not this endpoint's. " +
            "Use outputType=SelectList, which reads the rows before the connection is given back.");

    /// <summary>
    /// Refuses a lending factory (<c>dataSource=redb</c>) for a repository: a repository is called without an exchange to
    /// find the lender through, and it commits its own statements.
    /// </summary>
    public static void RefuseLending(ISqlConnectionFactory factory, string repository, string paramName)
    {
        if (factory.LendsConnection)
            throw new ArgumentException(
                $"{repository} keeps its rows on a connection of its own and commits them itself, and this connection factory " +
                "lends a connection (dataSource=redb) to one sql: step of an exchange. Give the repository a factory with a " +
                "connection string of its own (it may name the same database).", paramName);
    }

    /// <summary>
    /// A lent connection when the factory lends one (<see cref="ISqlConnectionFactory.LendsConnection"/>), otherwise a
    /// connection of the step's own from <see cref="ISqlConnectionFactory.CreateConnectionAsync"/>, refused (and closed)
    /// when an ambient transaction runs and the connection stays out of it.
    /// </summary>
    public static async Task<SqlConnectionLease> OpenAsync(
        ISqlConnectionFactory factory, IExchange exchange, bool readOnly, CancellationToken ct)
    {
        if (factory.LendsConnection)
            return await factory.LeaseAsync(exchange, readOnly, ct).ConfigureAwait(false);

        var connection = await factory.CreateConnectionAsync(readOnly, ct).ConfigureAwait(false);
        if (SqlAmbientTransaction.Refusal(connection) is { } refusal)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw refusal;
        }
        return SqlConnectionLease.Owned(connection);
    }
}
