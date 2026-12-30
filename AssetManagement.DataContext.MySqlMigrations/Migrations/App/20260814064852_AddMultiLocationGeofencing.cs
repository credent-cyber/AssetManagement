using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <inheritdoc />
    public partial class AddMultiLocationGeofencing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMainOffice",
                table: "WorkLocation",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LocationId",
                table: "AttendanceEvent",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CheckInLocationId",
                table: "AttendanceDay",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmployeeWorkLocation",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    WorkLocationId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeWorkLocation", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeWorkLocation");

            migrationBuilder.DropColumn(
                name: "IsMainOffice",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "LocationId",
                table: "AttendanceEvent");

            migrationBuilder.DropColumn(
                name: "CheckInLocationId",
                table: "AttendanceDay");
        }
    }
}
