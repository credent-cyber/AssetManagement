using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <inheritdoc />
    public partial class AddTimeVerified : Migration
    {
        /// <inheritdoc />
        // The column backfills to true, not to the CLR default of false. TimeVerified means "no
        // discrepancy was detected between the device clock and GPS time"; rows written before the
        // check existed were never suspected of anything, and false is rendered as a red
        // "time discrepancy / unverified device clock" warning against the employee. Defaulting to
        // false would put that warning on every historical punch in the system.
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TimeVerified",
                table: "AttendanceEvent",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "TimeVerified",
                table: "AttendanceDay",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TimeVerified",
                table: "AttendanceEvent");

            migrationBuilder.DropColumn(
                name: "TimeVerified",
                table: "AttendanceDay");
        }
    }
}
