namespace redb.Route.Abstractions;

/// <summary>
/// Repository that tracks message identifiers for idempotent consumption.
/// Implementations may use in-memory stores, Redis, or a database.
/// </summary>
public interface IIdempotentRepository
{
    /// <summary>
    /// Attempts to add the key. Returns true if the key was new (not a duplicate).
    /// Returns false if the key already exists (duplicate).
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if the message should be processed; false if it is a duplicate.</returns>
    Task<bool> Add(string key, CancellationToken ct = default);

    /// <summary>
    /// Confirms the key after successful processing.
    /// For implementations that use two-phase commit (add → process → confirm).
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    Task Confirm(string key, CancellationToken ct = default);

    /// <summary>
    /// Removes the key, allowing it to be reprocessed.
    /// Called on rollback or when retrying.
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    Task Remove(string key, CancellationToken ct = default);

    /// <summary>
    /// Checks if the key already exists in the repository.
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if the key exists.</returns>
    Task<bool> Contains(string key, CancellationToken ct = default);

    /// <summary>
    /// Removes all keys from the repository.
    /// Primarily for testing.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    Task Clear(CancellationToken ct = default);

    /// <summary>
    /// Whether <see cref="Add"/> writes through an ambient <see cref="System.Transactions.Transaction"/>, so that its
    /// rollback takes the key back. The idempotent consumer relies on it inside a <c>.Transacted()</c> block: a key that
    /// is part of the transaction goes with its rollback and stays with its commit, and the consumer must not remove it
    /// afterwards — another node may already hold the same key again. A repository that keeps its keys outside the
    /// transaction (in memory, say) returns <see langword="false"/>, the default, and the consumer removes the key itself
    /// when the transaction does not commit.
    /// </summary>
    bool JoinsAmbientTransaction => false;

    /// <summary>
    /// Claims the key as <see cref="Add"/> does, and when it is held already tells why: the message is still being
    /// processed under an earlier claim (<see cref="IdempotentClaim.InFlight"/>) or was processed and confirmed
    /// (<see cref="IdempotentClaim.Confirmed"/>). An unconfirmed claim older than <paramref name="abandonedAfter"/> is
    /// taken to be abandoned (its holder stopped between <see cref="Add"/> and <see cref="Confirm(string, CancellationToken)"/>) and is taken over
    /// (<see cref="IdempotentClaim.TakenOver"/>): the repository replaces exactly that claim, so when two callers try it at
    /// once one wins and the other gets <see cref="IdempotentClaim.InFlight"/>.
    /// <para>
    /// The default claims with <see cref="Add"/> and takes any held key for confirmed, which is what a caller of
    /// <see cref="Add"/> assumes. A repository that keeps the confirmed state and the time of the claim overrides it, so
    /// that a receiver can tell a resend of a message still in flight from a duplicate, and so that a claim left behind
    /// by a stopped node does not block its message for good.
    /// </para>
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="abandonedAfter">Age past which an unconfirmed claim is taken over; null never takes one over.</param>
    /// <param name="ct">Cancellation token.</param>
    async Task<IdempotentClaim> Claim(string key, TimeSpan? abandonedAfter, CancellationToken ct = default) =>
        await Add(key, ct).ConfigureAwait(false) ? IdempotentClaim.Claimed : IdempotentClaim.Confirmed;

    /// <summary>
    /// <see cref="Claim"/> that also names the claim it took: <see cref="IdempotentLease.Token"/> identifies this claim of
    /// the key, so that <see cref="Confirm(string, string?, CancellationToken)"/> and
    /// <see cref="Release(string, string?, CancellationToken)"/> act on it only while it is still the one held. A holder
    /// that outlived <paramref name="abandonedAfter"/> and was taken over then confirms or removes nothing of the new
    /// holder's claim.
    /// <para>
    /// The default answers <see cref="Claim"/> without a token, and the token methods then act on the key as
    /// <see cref="Confirm(string, CancellationToken)"/> and <see cref="Remove"/> do.
    /// </para>
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="abandonedAfter">Age past which an unconfirmed claim is taken over; null never takes one over.</param>
    /// <param name="ct">Cancellation token.</param>
    async Task<IdempotentLease> Lease(string key, TimeSpan? abandonedAfter, CancellationToken ct = default) =>
        new(await Claim(key, abandonedAfter, ct).ConfigureAwait(false), null);

    /// <summary>
    /// Confirms the claim <paramref name="token"/> names (from <see cref="Lease"/>) after successful processing. Returns
    /// false, and confirms nothing, when the key is no longer held by that claim: it was taken over or removed. A null
    /// token confirms the key as <see cref="Confirm(string, CancellationToken)"/> does.
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="token">The <see cref="IdempotentLease.Token"/> of the claim.</param>
    /// <param name="ct">Cancellation token.</param>
    async Task<bool> Confirm(string key, string? token, CancellationToken ct = default)
    {
        await Confirm(key, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Removes the claim <paramref name="token"/> names (from <see cref="Lease"/>), so the message can be processed again.
    /// Returns false, and removes nothing, when the key is no longer held by that claim: another holder's claim stays. A
    /// null token removes the key as <see cref="Remove"/> does.
    /// </summary>
    /// <param name="key">Unique message identifier.</param>
    /// <param name="token">The <see cref="IdempotentLease.Token"/> of the claim.</param>
    /// <param name="ct">Cancellation token.</param>
    async Task<bool> Release(string key, string? token, CancellationToken ct = default)
    {
        await Remove(key, ct).ConfigureAwait(false);
        return true;
    }
}

/// <summary>The outcome of <see cref="IIdempotentRepository.Lease"/>: the claim's outcome and, when the caller holds it, its token.</summary>
/// <param name="Outcome">As <see cref="IIdempotentRepository.Claim"/> answers.</param>
/// <param name="Token">
/// The id of the claim the caller holds (<see cref="IdempotentClaim.Claimed"/> or <see cref="IdempotentClaim.TakenOver"/>),
/// for <see cref="IIdempotentRepository.Confirm(string, string?, CancellationToken)"/> and
/// <see cref="IIdempotentRepository.Release(string, string?, CancellationToken)"/>; null otherwise, and from a repository
/// that keeps no claim ids.
/// </param>
public readonly record struct IdempotentLease(IdempotentClaim Outcome, string? Token)
{
    /// <summary>Whether the caller holds the claim and processes the message.</summary>
    public bool Holds => Outcome is IdempotentClaim.Claimed or IdempotentClaim.TakenOver;
}

/// <summary>The outcome of <see cref="IIdempotentRepository.Claim"/>.</summary>
public enum IdempotentClaim
{
    /// <summary>The key was new: the caller holds the claim and processes the message.</summary>
    Claimed,

    /// <summary>An abandoned, unconfirmed claim was replaced: the caller holds the claim and processes the message.</summary>
    TakenOver,

    /// <summary>Another claim of the key is not confirmed yet: its message is still being processed.</summary>
    InFlight,

    /// <summary>The message was processed and its claim confirmed: a duplicate.</summary>
    Confirmed,
}
