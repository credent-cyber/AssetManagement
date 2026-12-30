using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <summary>
    /// The attendance edit audit table.
    ///
    /// This migration shipped on 2026-09-15 without its [DbContext] and [Migration] attributes, so
    /// EF never found it and production never got the table: day detail, the admin day edit and its
    /// history all failed on "table doesn't exist". With the attributes it now runs on the next
    /// start — EF applies a migration missing from the history even when newer ones are recorded.
    ///
    /// Idempotent on purpose. If someone created the table by hand in the meantime, a plain
    /// CreateTable would fail startup and the deploy would roll back; CREATE TABLE IF NOT EXISTS
    /// (with the index inside it, since MySQL has no CREATE INDEX IF NOT EXISTS) just records it.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260915120000_AddAttendanceEditAudit")]
    public partial class AddAttendanceEditAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `AttendanceEditAudit` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `EmployeeId` int NOT NULL,
    `Date` date NOT NULL,
    `EditedByEmployeeId` int NOT NULL,
    `EditedByName` varchar(160) CHARACTER SET utf8mb4 NOT NULL,
    `EditedAt` datetime(6) NOT NULL,
    `OldCheckInAt` datetime(6) NULL,
    `OldCheckOutAt` datetime(6) NULL,
    `OldStatus` int NOT NULL,
    `NewCheckInAt` datetime(6) NULL,
    `NewCheckOutAt` datetime(6) NULL,
    `NewStatus` int NOT NULL,
    `Reason` varchar(500) CHARACTER SET utf8mb4 NOT NULL,
    CONSTRAINT `PK_AttendanceEditAudit` PRIMARY KEY (`Id`),
    KEY `IX_AttendanceEditAudit_EmployeeId_Date` (`EmployeeId`, `Date`)
) CHARACTER SET=utf8mb4;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS `AttendanceEditAudit`;");
        }
    }
}
