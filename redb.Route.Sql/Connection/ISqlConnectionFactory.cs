using System.Data.Common;
using redb.Route.Abstractions;

namespace redb.Route.Sql.Connection;

/// <summary>
/// Abstraction for creating <see cref="DbConnection"/> instances.
/// Implementations may provide pooling, read/write splitting, or failover.
/// </summary>
/// <remarks>
/// The <c>sql:</c> producers take their connection through <see cref="LeaseAsync"/>. Its default body opens a connection
/// of the endpoint's own with <see cref="CreateConnectionAsync"/>, so a factory that implements only that method works as
/// before. A factory that lends a connection someone else owns (<c>dataSource=redb</c>: the connection a redb service
/// works on, in the transaction redb's commands run in) implements <see cref="LeaseAsync"/> and
/// <see cref="LendsConnection"/>.
/// </remarks>
public interface ISqlConnectionFactory
{
    /// <summary>Creates an opened database connection.</summary>
    /// <param name="readOnly">Hint for read/write split: true = read replica, false = primary.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An opened <see cref="DbConnection"/>.</returns>
    Task<DbConnection> CreateConnectionAsync(bool readOnly = false, CancellationToken ct = default);

    /// <summary>
    /// True when <see cref="LeaseAsync"/> lends a connection the endpoint does not own. The endpoint then begins no
    /// transaction of its own (it runs in the lender's transaction, or in autocommit when there is none), keeps no reader
    /// open past the step (<c>outputType=StreamList</c> is refused), and is refused where no exchange holds the lease (the
    /// polling consumer, the idempotent and claim-check repositories). Default: false.
    /// </summary>
    bool LendsConnection => false;

    /// <summary>
    /// The factory a data source name with a qualifier stands for: <c>dataSource=redb:orders</c> finds the factory
    /// registered under <c>redb</c> and asks it for <c>orders</c>. Called when the endpoint resolves its factory (the
    /// producer's start, and every exchange), with null for the bare name. Throws when the qualifier names nothing the
    /// factory knows, so a wrong name fails at start. Default: this factory for the bare name, a refusal for a qualifier.
    /// </summary>
    /// <param name="qualifier">The part of the data source name after the first <c>:</c>; null for the bare name.</param>
    ISqlConnectionFactory ForQualifier(string? qualifier)
        => qualifier is null
            ? this
            : throw new InvalidOperationException(
                $"{GetType().Name} takes no qualifier, and the data source name asks for '{qualifier}'. Register a " +
                $"connection factory under the whole name, or remove ':{qualifier}' from the data source.");

    /// <summary>
    /// The connection one <c>sql:</c> step runs on, given back when the lease is disposed. Default: a connection of the
    /// step's own from <see cref="CreateConnectionAsync"/>, closed when the lease is disposed.
    /// </summary>
    /// <param name="exchange">The exchange the step runs for; a lending factory finds the lender through it.</param>
    /// <param name="readOnly">Hint for read/write split, as in <see cref="CreateConnectionAsync"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    async Task<SqlConnectionLease> LeaseAsync(IExchange exchange, bool readOnly = false, CancellationToken ct = default)
        => SqlConnectionLease.Owned(await CreateConnectionAsync(readOnly, ct).ConfigureAwait(false));
}
