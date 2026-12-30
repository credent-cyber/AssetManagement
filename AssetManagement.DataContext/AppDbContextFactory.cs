using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AssetManagement.DataContext
{
    // Design-time only. `dotnet ef` uses these to build a context without starting the Server
    // host, which would otherwise run the whole startup pipeline just to add a migration.
    // The connection strings here are never used at runtime — the app configures its own from
    // appsettings and the environment.
    //
    // Provider selection: the app supports both SQLite and MySQL, and EF migrations are
    // provider-specific, so each provider needs its own migration set in its own assembly.
    // Setting DESIGN_MYSQL_CONNECTION switches these factories to MySQL, which is how the
    // AssetManagement.DataContext.MySqlMigrations set is scaffolded. Unset — the normal case —
    // they stay on SQLite and target the migrations in this assembly.
    //
    // Selecting the provider here rather than through the Server's own configuration is
    // deliberate: EF prefers IDesignTimeDbContextFactory over the startup host, so a factory that
    // hard-codes a provider silently wins over anything set in appsettings or the environment.

    internal static class DesignTimeProvider
    {
        internal const string MySqlMigrationsAssembly = "AssetManagement.DataContext.MySqlMigrations";

        internal static string? MySqlConnection => WithOldGuids(
            Environment.GetEnvironmentVariable("DESIGN_MYSQL_CONNECTION"));

        /// <summary>
        /// Forces OldGuids=True onto the design-time connection, because the runtime one has it
        /// (appsettings MySqlConnection and MySqlAuthDbConnection both set it) and Pomelo maps Guid
        /// to binary(16) with it and char(36) without.
        ///
        /// Leave it off and every scaffold silently emits nine AlterColumn operations converting
        /// the existing ConcurrencyToken columns from binary(16) to char(36) — a rewrite of live
        /// concurrency tokens that has nothing to do with whatever the migration was meant to add.
        /// Getting that wrong is invisible until it reaches a database with rows in it.
        /// </summary>
        private static string? WithOldGuids(string? connection)
        {
            if (string.IsNullOrWhiteSpace(connection)) return connection;
            if (connection.Contains("OldGuids", StringComparison.OrdinalIgnoreCase)) return connection;

            return connection.TrimEnd().EndsWith(';')
                ? connection + "OldGuids=True;"
                : connection + ";OldGuids=True;";
        }

        // Pinned rather than probed: scaffolding a migration should not require a reachable
        // server. Override with DESIGN_MYSQL_VERSION if the target server differs enough to
        // matter — the value only affects the DDL EF generates.
        internal static ServerVersion MySqlVersion =>
            new MySqlServerVersion(Version.Parse(
                Environment.GetEnvironmentVariable("DESIGN_MYSQL_VERSION") ?? "8.0.46"));
    }

    public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            var mySql = DesignTimeProvider.MySqlConnection;

            if (string.IsNullOrWhiteSpace(mySql))
                builder.UseSqlite("Data Source=./Data/Asset-db.db");
            else
                builder.UseMySql(mySql, DesignTimeProvider.MySqlVersion,
                    o => o.MigrationsAssembly(DesignTimeProvider.MySqlMigrationsAssembly));

            return new AppDbContext(builder.Options);
        }
    }

    public class AuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
    {
        public AuthDbContext CreateDbContext(string[] args)
        {
            var builder = new DbContextOptionsBuilder<AuthDbContext>();
            var mySql = DesignTimeProvider.MySqlConnection;

            if (string.IsNullOrWhiteSpace(mySql))
                builder.UseSqlite("Data Source=./Data/AssetAUTH-db.db");
            else
                builder.UseMySql(mySql, DesignTimeProvider.MySqlVersion,
                    o => o.MigrationsAssembly(DesignTimeProvider.MySqlMigrationsAssembly));

            return new AuthDbContext(builder.Options);
        }
    }
}
