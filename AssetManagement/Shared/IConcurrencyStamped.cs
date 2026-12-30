using System;

namespace AssetManagement.Dto
{
    /// <summary>
    /// Marks an entity that must not be lost-updated. Its token is re-stamped on every insert and
    /// update by AppDbContext, and included in the WHERE clause of updates, so a second writer who
    /// loaded the row before the first one saved fails instead of silently overwriting.
    ///
    /// The token is application-managed rather than a database rowversion on purpose: production is
    /// SQLite, which has no native rowversion — a [Timestamp] byte[] there compiles, runs, and
    /// enforces nothing. A stamped Guid works the same on every provider.
    /// </summary>
    public interface IConcurrencyStamped
    {
        Guid ConcurrencyToken { get; set; }
    }
}
