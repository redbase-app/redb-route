using System.Data.Common;

namespace redb.Route.Sql.Connection;

/// <summary>
/// The connection one <c>sql:</c> step runs on: an open connection, the transaction its commands must be bound to, and
/// how it is given back. <see cref="Owned"/> wraps a connection of the step's own, closed on release; <see cref="Borrowed"/>
/// wraps a connection someone else owns (redb's, through <c>dataSource=redb</c>), handed back on release and never closed.
/// </summary>
public sealed class SqlConnectionLease : IAsyncDisposable
{
    private readonly Func<ValueTask> _release;
    private int _released;

    private SqlConnectionLease(DbConnection connection, DbTransaction? transaction, bool isBorrowed, Func<ValueTask> release)
    {
        Connection = connection;
        Transaction = transaction;
        IsBorrowed = isBorrowed;
        _release = release;
    }

    /// <summary>A connection of the step's own: <see cref="DisposeAsync"/> disposes it.</summary>
    /// <param name="connection">The opened connection.</param>
    public static SqlConnectionLease Owned(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new SqlConnectionLease(connection, null, isBorrowed: false, connection.DisposeAsync);
    }

    /// <summary>
    /// A connection the step does not own. <paramref name="release"/> gives it back once and must not close it. The step
    /// begins no transaction of its own on it, binds every command to <paramref name="transaction"/>, and keeps no reader
    /// open past the release.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction the commands must be bound to; null when the driver runs them in the
    /// connection's transaction by itself (an enlisted connection) or none is active (autocommit).</param>
    /// <param name="release">Gives the connection back; called once by <see cref="DisposeAsync"/>.</param>
    public static SqlConnectionLease Borrowed(DbConnection connection, DbTransaction? transaction, Func<ValueTask> release)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(release);
        return new SqlConnectionLease(connection, transaction, isBorrowed: true, release);
    }

    /// <summary>The open connection.</summary>
    public DbConnection Connection { get; }

    /// <summary>The transaction every command must be bound to; null when none is needed. <see cref="CreateCommand"/> binds it.</summary>
    public DbTransaction? Transaction { get; }

    /// <summary>True when the connection is lent (<see cref="Borrowed"/>): the step neither owns it nor its transaction.</summary>
    public bool IsBorrowed { get; }

    /// <summary>A command on <see cref="Connection"/>, bound to <see cref="Transaction"/>. The caller disposes it.</summary>
    public DbCommand CreateCommand()
    {
        if (Volatile.Read(ref _released) != 0)
            throw new ObjectDisposedException(nameof(SqlConnectionLease), "The lease was already released.");
        var command = Connection.CreateCommand();
        command.Transaction = Transaction;
        return command;
    }

    /// <summary>Gives the connection back: disposes an owned one, hands a borrowed one back. The second call does nothing.</summary>
    public ValueTask DisposeAsync()
        => Interlocked.Exchange(ref _released, 1) != 0 ? default : _release();
}
