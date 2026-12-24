using redb.Core.Exceptions;
using redb.Core.Utils;

namespace redb.Route.Llm.Storage.Redb;

/// <summary>
/// The two ways a store's read-then-save of a keyed row loses to another writer of the same key: an insert meets the
/// row another writer just inserted (unique key), or an update meets the row another writer just deleted (the row is in
/// the trash and redb refuses the save before writing anything). Either way nothing was written and the store reads the
/// key again. Every loss means the other writer finished its own insert or delete, so the reads again end when the
/// other writers of the key stop.
/// </summary>
internal static class StoreRace
{
    /// <summary>Whether <paramref name="ex"/> is a lost race on the key rather than a real error.</summary>
    public static bool IsLost(Exception ex) =>
        ex is RedbUniqueViolationException
        || ex is RedbSchemeMismatchException { ActualSchemeId: RedbTypeIds.DeletedScheme };
}
