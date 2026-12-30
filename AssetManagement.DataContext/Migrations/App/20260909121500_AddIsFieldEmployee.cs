using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20260909121500_AddIsFieldEmployee")]
    public partial class AddIsFieldEmployee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsFieldEmployee",
                table: "Employee",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsFieldCheckIn",
                table: "AttendanceDay",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsFieldPunch",
                table: "AttendanceEvent",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsFieldEmployee",
                table: "Employee");

            migrationBuilder.DropColumn(
                name: "IsFieldCheckIn",
                table: "AttendanceDay");

            migrationBuilder.DropColumn(
                name: "IsFieldPunch",
                table: "AttendanceEvent");
        }
    }
}
