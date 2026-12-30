using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <summary>The trail of admin edits to a day's attendance: who, when, why, and before/after.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260915120000_AddAttendanceEditAudit")]
    public partial class AddAttendanceEditAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttendanceEditAudit",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    EditedByEmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EditedByName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    EditedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    OldCheckInAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    OldCheckOutAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    OldStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    NewCheckInAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NewCheckOutAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NewStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceEditAudit", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceEditAudit_EmployeeId_Date",
                table: "AttendanceEditAudit",
                columns: new[] { "EmployeeId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttendanceEditAudit");
        }
    }
}
