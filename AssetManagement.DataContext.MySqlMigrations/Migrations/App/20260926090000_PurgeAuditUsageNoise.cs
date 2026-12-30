using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <summary>
    /// Removes audit entries that recorded nothing but an API key being used. ApiKeyService stamps
    /// ApiClient.LastUsedOn on every mobile call, and until that column was ignored each stamp was
    /// logged as "Updated · Api client" — most of the log. Only rows whose sole change is
    /// "Last used on" go; anything else about an API client (a new key, a revocation) stays.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260926090000_PurgeAuditUsageNoise")]
    public partial class PurgeAuditUsageNoise : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DELETE FROM AuditEntry
WHERE Area = 'Api client'
  AND Action = 2
  AND Changes LIKE '[{""Field"":""Last used on"",%'
  AND Changes NOT LIKE '%},{%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The deleted rows held no information worth restoring.
        }
    }
}
