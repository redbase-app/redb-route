using redb.Core.Attributes;

namespace redb.Route.RedbCore.Models;

/// <summary>
/// Props model for idempotent message tracking.
/// Stored via <see cref="redb.Core.IRedbService"/> — works on any redb-supported database
/// (PostgreSQL, SQL Server, SQLite) without raw DDL.
/// </summary>
[RedbScheme("Route Idempotent Entry")]
public class IdempotentEntryProps
{
    /// <summary>Route/processor scope identifier.</summary>
    public string ProcessorName { get; set; } = string.Empty;

    /// <summary>Unique message key (correlation ID, dedup key).</summary>
    public string MessageKey { get; set; } = string.Empty;

    /// <summary>Timestamp when the entry was created (UTC).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Whether processing has been confirmed (two-phase commit).</summary>
    public bool Confirmed { get; set; }

    /// <summary>
    /// The id of the claim that holds the key, handed out by <c>Lease</c> and checked by the token <c>Confirm</c> and
    /// <c>Release</c>. Null for a key taken by <c>Add</c> and for entries written before 4.8.0.
    /// </summary>
    public string? ClaimId { get; set; }
}
