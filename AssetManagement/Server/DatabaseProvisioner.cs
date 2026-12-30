using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace AssetManagement.Server
{
    /// <summary>
    /// Brings each database up to the current model at startup.
    ///
    /// The schema used to be created with EnsureCreated() and then patched by several hundred
    /// lines of idempotent ALTER/CREATE, because EnsureCreated builds a new database from the
    /// model but never alters an existing one. Migrations own the schema now.
    ///
    /// Databases from that era already match the baseline but carry no migration history, so the
    /// baseline is *recorded* as applied rather than replayed — replaying it would try to CREATE
    /// tables that already hold live data, which is the failure this replaces.
    /// </summary>
    public static class DatabaseProvisioner
    {
        /// <param name="sentinelTable">
        /// A table that exists only once the schema is real. Its presence separates a database
        /// from the EnsureCreated era (adopt at baseline) from an empty one (build from scratch).
        /// Testing for "any table at all" would not work: both existing databases already carry
        /// an empty __EFMigrationsHistory left behind by an earlier Migrate() attempt.
        /// </param>
        public static void Provision<TContext>(TContext db, string sentinelTable, ILogger logger)
            where TContext : DbContext
        {
            var context = typeof(TContext).Name;
            var creator = db.GetService<IRelationalDatabaseCreator>();
            var history = db.GetService<IHistoryRepository>();

            if (creator.Exists() && TableExists(db, sentinelTable))
            {
                var applied = history.Exists()
                    ? db.Database.GetAppliedMigrations().ToList()
                    : new List<string>();

                if (applied.Count == 0)
                {
                    var baseline = db.Database.GetMigrations().FirstOrDefault()
                        ?? throw new InvalidOperationException(
                            $"{context} has no migrations, so an existing database cannot be adopted.");

                    Adopt(db, history, baseline);
                    logger.LogInformation(
                        "{Context}: adopted existing schema at baseline {Baseline}; no tables recreated.",
                        context, baseline);
                }

                ClearStaleMigrationLock(db, context, logger);
            }

            db.Database.Migrate();
            logger.LogInformation("{Context}: schema up to date.", context);
        }

        /// <summary>
        /// Number of minutes after which a migration lock cannot belong to a living process.
        /// The app runs as a single Kestrel instance and its migrations take seconds.
        /// </summary>
        private static readonly TimeSpan StaleLockAfter = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Removes a migration lock left behind by a process that died mid-migration.
        ///
        /// EF inserts a row into __EFMigrationsLock before applying migrations and deletes it
        /// afterwards. If the process dies in between, the row survives and every later Migrate()
        /// blocks on it indefinitely — no error, no timeout, just a server that never finishes
        /// starting. Asset-db has carried exactly such a row since the abandoned migration attempt
        /// that caused startup to be reverted to EnsureCreated in the first place.
        /// </summary>
        private static void ClearStaleMigrationLock(DbContext db, string context, ILogger logger)
        {
            const string lockTable = "__EFMigrationsLock";
            if (!TableExists(db, lockTable)) return;

            var sqlite = db.Database.IsSqlite();
            var table = sqlite ? $"\"{lockTable}\"" : $"`{lockTable}`";
            var timestamp = sqlite ? "\"Timestamp\"" : "`Timestamp`";

            var connection = db.Database.GetDbConnection();
            var wasClosed = connection.State != ConnectionState.Open;
            if (wasClosed) connection.Open();
            try
            {
                object? raw;
                using (var read = connection.CreateCommand())
                {
                    read.CommandText = $"SELECT {timestamp} FROM {table} ORDER BY 1 LIMIT 1";
                    raw = read.ExecuteScalar();
                }

                if (raw is null || raw is DBNull) return;   // no lock held

                var held = DateTimeOffset.TryParse(raw.ToString(), out var acquired)
                    ? DateTimeOffset.UtcNow - acquired
                    : TimeSpan.MaxValue;                    // unparseable: treat as abandoned

                if (held < StaleLockAfter)
                {
                    logger.LogWarning(
                        "{Context}: a migration lock was taken {Age} ago and looks active; leaving it alone.",
                        context, held);
                    return;
                }

                using var clear = connection.CreateCommand();
                clear.CommandText = $"DELETE FROM {table}";
                var removed = clear.ExecuteNonQuery();

                logger.LogWarning(
                    "{Context}: cleared {Count} abandoned migration lock(s) held since {Acquired}. " +
                    "A previous process died mid-migration; startup would otherwise block forever.",
                    context, removed, raw);
            }
            finally
            {
                if (wasClosed) connection.Close();
            }
        }

        private static void Adopt(DbContext db, IHistoryRepository history, string migrationId)
        {
            if (!history.Exists())
                db.Database.ExecuteSqlRaw(history.GetCreateScript());

            var efVersion = typeof(DbContext).Assembly.GetName().Version?.ToString(3) ?? "9.0.0";
            db.Database.ExecuteSqlRaw(history.GetInsertScript(new HistoryRow(migrationId, efVersion)));
        }

        private static bool TableExists(DbContext db, string table)
        {
            var connection = db.Database.GetDbConnection();
            var wasClosed = connection.State != ConnectionState.Open;
            if (wasClosed) connection.Open();
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = db.Database.IsSqlite()
                    ? "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table"
                    : "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = @table";

                var parameter = command.CreateParameter();
                parameter.ParameterName = "@table";
                parameter.Value = table;
                command.Parameters.Add(parameter);

                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
            finally
            {
                if (wasClosed) connection.Close();
            }
        }

        /// <summary>
        /// Adds any default AppSettings key that is missing.
        ///
        /// The model seeds ProbationMonths. The remaining keys used to be seeded from a block that
        /// only ran when the table was absent, so installations that already had the table never
        /// received keys added later. Running unconditionally and inserting only what is missing
        /// makes that reachable again, and is a no-op once current.
        /// </summary>
        public static void SeedAppSettings(AppDbContext db, ILogger logger)
        {
            var defaults = new[]
            {
                ("ProbationMonths", "3", "Auto-promote employees from Probation to Permanent after this many months from their join date"),
                ("HRName", "HR Department", "HR contact name shown in onboarding emails"),
                ("HRMobile", "", "HR contact mobile shown in onboarding emails"),
                ("HREmail", "", "HR contact email shown in onboarding emails"),
                ("OnboardingEmailSubject", "Welcome! Please Complete Your Onboarding Form", "Email subject line for onboarding invitations"),
            };

            var existing = db.AppSettings.Select(s => s.Key).ToHashSet();
            var missing = defaults
                .Where(d => !existing.Contains(d.Item1))
                .Select(d => new AppSetting { Key = d.Item1, Value = d.Item2, Description = d.Item3 })
                .ToList();

            if (missing.Count == 0) return;

            db.AppSettings.AddRange(missing);
            db.SaveChanges();
            logger.LogInformation("Seeded missing AppSettings keys: {Keys}",
                string.Join(", ", missing.Select(m => m.Key)));
        }
    }
}
