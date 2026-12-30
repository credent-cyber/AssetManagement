using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <inheritdoc />
    public partial class AddManagerAuditFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastManagerChangeAt",
                table: "Employee",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastManagerChangedBy",
                table: "Employee",
                type: "TEXT",
                nullable: true);

            // TimeVerified on AttendanceEvent and AttendanceDay is deliberately absent here:
            // 20260905080028_AddTimeVerified already adds both columns. This migration was
            // scaffolded against a snapshot that predated it, so it carried a second copy —
            // applying the set to a fresh database failed with "duplicate column name".
            // That earlier migration is also the one to keep: it backfills existing rows to
            // true, where this copy defaulted them to false and would have flagged every
            // historical punch as an unverified device clock.

            migrationBuilder.CreateTable(
                name: "AttendanceSecurityFlag",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    AttemptedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Latitude = table.Column<double>(type: "REAL", nullable: false),
                    Longitude = table.Column<double>(type: "REAL", nullable: false),
                    DistanceMeters = table.Column<double>(type: "REAL", nullable: true),
                    Details = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceSecurityFlag", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceSecurityFlag_EmployeeId",
                table: "AttendanceSecurityFlag",
                column: "EmployeeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttendanceSecurityFlag");

            migrationBuilder.DropColumn(
                name: "LastManagerChangeAt",
                table: "Employee");

            migrationBuilder.DropColumn(
                name: "LastManagerChangedBy",
                table: "Employee");
        }
    }
}
