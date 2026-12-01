using System.Data.Common;

namespace redb.Route.Tests.Shared;

/// <summary>
/// Where the database suites find PostgreSQL and SQL Server. The connection strings in the tests and their
/// appsettings stay as they are; <c>REDB_TEST_PG</c> (<c>host:port</c>) and <c>REDB_TEST_MSSQL</c> (<c>host,port</c>)
/// move them to another server, for example the release gate's fresh test databases instead of a machine's permanent
/// ones. Without the variables a connection string comes back unchanged. A variable that carries a whole connection
/// string of its own (ROUTE_SQL_PG_CS, REDB_MSSQL_CS and the like) still wins: these apply only to the defaults.
/// <c>REDB_TEST_MSSQL_DATABASE</c> also replaces the database of a SQL Server string: the Linux gate runs the suites on
/// the host's permanent SQL Server, in a database of the run, never in the shared <c>redb</c> the strings name.
/// </summary>
internal static class TestDatabases
{
    public const string PostgresVariable = "REDB_TEST_PG";
    public const string MsSqlVariable = "REDB_TEST_MSSQL";
    public const string MsSqlDatabaseVariable = "REDB_TEST_MSSQL_DATABASE";

    /// <summary>The PostgreSQL connection string, with host and port from <c>REDB_TEST_PG</c> when it is set.</summary>
    public static string Postgres(string connectionString)
        => Postgres(connectionString, Environment.GetEnvironmentVariable(PostgresVariable));

    /// <summary>The PostgreSQL connection string moved to <paramref name="target"/> (<c>host:port</c>); null or empty keeps it.</summary>
    public static string Postgres(string connectionString, string? target)
    {
        target = target?.Trim();
        if (string.IsNullOrEmpty(target)) return connectionString;

        var colon = target.LastIndexOf(':');
        var host = colon > 0 ? target[..colon] : target;
        var port = colon > 0 ? target[(colon + 1)..] : "5432";

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        foreach (var key in new[] { "Host", "Server", "Port" })
            builder.Remove(key);
        builder["Host"] = host;
        builder["Port"] = port;
        return builder.ConnectionString;
    }

    /// <summary>
    /// The SQL Server connection string, with its server from <c>REDB_TEST_MSSQL</c> and its database from
    /// <c>REDB_TEST_MSSQL_DATABASE</c> when they are set.
    /// </summary>
    public static string MsSql(string connectionString)
        => MsSql(connectionString, Environment.GetEnvironmentVariable(MsSqlVariable),
                 Environment.GetEnvironmentVariable(MsSqlDatabaseVariable));

    /// <summary>
    /// The SQL Server connection string moved to <paramref name="target"/> (<c>host,port</c>) and to
    /// <paramref name="database"/>; null or empty keeps that part.
    /// </summary>
    public static string MsSql(string connectionString, string? target, string? database = null)
    {
        target = target?.Trim();
        database = database?.Trim();
        if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(database)) return connectionString;

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        if (!string.IsNullOrEmpty(target))
        {
            foreach (var key in new[] { "Server", "Data Source", "Address", "Addr", "Network Address" })
                builder.Remove(key);
            builder["Server"] = target;
        }
        if (!string.IsNullOrEmpty(database))
        {
            foreach (var key in new[] { "Database", "Initial Catalog" })
                builder.Remove(key);
            builder["Database"] = database;
        }
        return builder.ConnectionString;
    }
}
