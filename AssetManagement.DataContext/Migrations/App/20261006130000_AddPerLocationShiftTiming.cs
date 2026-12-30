using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261006130000_AddPerLocationShiftTiming")]
    public partial class AddPerLocationShiftTiming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CheckInTime",
                table: "WorkLocation",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EarlyCheckInWindowMinutes",
                table: "WorkLocation",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LateCutoffTime",
                table: "WorkLocation",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HalfDayEdgeTime",
                table: "WorkLocation",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CheckOutTime",
                table: "WorkLocation",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrimary",
                table: "EmployeeWorkLocation",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CheckInTime",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "EarlyCheckInWindowMinutes",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "LateCutoffTime",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "HalfDayEdgeTime",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "CheckOutTime",
                table: "WorkLocation");

            migrationBuilder.DropColumn(
                name: "IsPrimary",
                table: "EmployeeWorkLocation");
        }
    }
}
