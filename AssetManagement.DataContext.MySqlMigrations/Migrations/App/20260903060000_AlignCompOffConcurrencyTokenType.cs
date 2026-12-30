using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using AssetManagement.DataContext;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <summary>
    /// The hand-written AddWorkingDayOverride and AddCompOffSystem typed ConcurrencyToken as
    /// char(36) ascii. Every other table in this database holds it as binary(16), which is what
    /// Pomelo maps a Guid to while the connection string carries OldGuids=True — so those two
    /// tables disagreed with the mapping the application actually uses to read and write them.
    ///
    /// Both tables are empty, so this is a straight retype rather than a conversion. Doing it now,
    /// before the comp-off feature is used, avoids having to unpick mangled tokens later.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260903060000_AlignCompOffConcurrencyTokenType")]
    public partial class AlignCompOffConcurrencyTokenType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ConcurrencyToken",
                table: "CompOffCredit",
                type: "binary(16)",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "char(36)");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConcurrencyToken",
                table: "WorkingDayOverride",
                type: "binary(16)",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "char(36)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ConcurrencyToken",
                table: "WorkingDayOverride",
                type: "char(36)",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "binary(16)")
                .Annotation("MySql:CharSet", "ascii");

            migrationBuilder.AlterColumn<Guid>(
                name: "ConcurrencyToken",
                table: "CompOffCredit",
                type: "char(36)",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "binary(16)")
                .Annotation("MySql:CharSet", "ascii");
        }
    }
}
