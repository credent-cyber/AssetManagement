using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AssetManagement.Server.Infrastructure
{
    /// <summary>
    /// SQLite is a single writer with no useful defaults for a workload that concentrates the whole
    /// workforce's check-in/out into two narrow windows. On every connection open this runs the
    /// pragmas that make concurrent access survivable:
    ///  - <c>journal_mode=WAL</c>: readers don't block the writer and vice-versa.
    ///  - <c>busy_timeout=5000</c>: a writer that finds the database locked waits up to 5s instead of
    ///    failing immediately with SQLITE_BUSY.
    ///  - <c>synchronous=NORMAL</c>: safe with WAL, and far faster than the FULL default.
    /// </summary>
    public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
            => Apply(connection);

        public override async Task ConnectionOpenedAsync(
            DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = Pragmas;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        private static void Apply(DbConnection connection)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = Pragmas;
            cmd.ExecuteNonQuery();
        }

        private const string Pragmas =
            "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
    }
}
