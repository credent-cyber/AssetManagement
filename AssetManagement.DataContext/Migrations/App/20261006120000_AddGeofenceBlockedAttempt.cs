using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261006120000_AddGeofenceBlockedAttempt")]
    public partial class AddGeofenceBlockedAttempt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GeofenceBlockedAttempt",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    AttemptType = table.Column<int>(type: "INTEGER", nullable: false),
                    AttemptedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Latitude = table.Column<double>(type: "REAL", nullable: false),
                    Longitude = table.Column<double>(type: "REAL", nullable: false),
                    AccuracyMeters = table.Column<double>(type: "REAL", nullable: true),
                    DistanceMeters = table.Column<double>(type: "REAL", nullable: true),
                    NearestOfficeName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    ClientAddress = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    GpsTimestamp = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TimeVerified = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GeofenceBlockedAttempt", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GeofenceBlockedAttempt_EmployeeId_AttemptedAt",
                table: "GeofenceBlockedAttempt",
                columns: new[] { "EmployeeId", "AttemptedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GeofenceBlockedAttempt");
        }
    }
}
