using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261028160000_AddRegularizationEscalationTimers")]
    public partial class AddRegularizationEscalationTimers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "Reminder24hSentAt",
                table: "AttendanceRegularization",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "Escalated48hSentAt",
                table: "AttendanceRegularization",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Reminder24hSentAt",
                table: "AttendanceRegularization");

            migrationBuilder.DropColumn(
                name: "Escalated48hSentAt",
                table: "AttendanceRegularization");
        }
    }
}
