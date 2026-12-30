using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <summary>
    /// Creates the CompanyEvent table.
    ///
    /// Written as raw SQL with IF NOT EXISTS rather than <c>migrationBuilder.CreateTable</c>, because
    /// this migration has to cope with two different histories.
    ///
    /// It shipped without a <c>.Designer.cs</c>, so it carried no <see cref="MigrationAttribute"/>
    /// and Entity Framework never discovered it. On existing databases the table was created by some
    /// other route and the later AddEventImageUrl migration applied on top of it quite happily, so
    /// nothing looked wrong. On a fresh database — every test run, and every new deployment — the
    /// table was simply never created, and AddEventImageUrl then failed trying to add a column to
    /// something that did not exist, taking the whole migration chain down with it.
    ///
    /// Registering it (see the accompanying Designer) fixes the fresh case but means EF will now try
    /// to apply it to existing databases, where the table is already there. IF NOT EXISTS is what
    /// lets the same migration be correct in both situations: it creates the table where it is
    /// missing and does nothing where it is not, so the row lands in __EFMigrationsHistory either
    /// way and the two histories converge.
    ///
    /// SQLite-specific, which is safe here — every context in this solution is on UseSqlite.
    /// </summary>
    public partial class AddCompanyEvent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Column set deliberately excludes ImageUrl: that arrives in AddEventImageUrl, which
            // runs after this one. Creating it here would leave the later migration adding a column
            // that already exists.
            migrationBuilder.Sql(@"
                CREATE TABLE IF NOT EXISTS ""CompanyEvent"" (
                    ""Id""          INTEGER NOT NULL CONSTRAINT ""PK_CompanyEvent"" PRIMARY KEY AUTOINCREMENT,
                    ""Title""       TEXT    NOT NULL,
                    ""Description"" TEXT    NULL,
                    ""EventDate""   TEXT    NOT NULL,
                    ""Category""    TEXT    NOT NULL,
                    ""Location""    TEXT    NULL,
                    ""CreatedAt""   TEXT    NOT NULL
                );");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TABLE IF EXISTS ""CompanyEvent"";");
        }
    }
}
