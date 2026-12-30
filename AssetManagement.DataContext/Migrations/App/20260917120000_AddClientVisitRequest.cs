using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <summary>
    /// Client-visit attendance: the request table and AttendanceDay.IsClientVisit.
    ///
    /// Only the MySQL set had this migration, so a local SQLite database never got either — and
    /// since IsClientVisit is a mapped column, every attendance-day query failed locally with "no
    /// such column". The tests hid it by creating both with raw SQL. The SQLite twin of
    /// AssetManagement.DataContext.MySqlMigrations/Migrations/App/20260917120000_AddClientVisitRequest.cs.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260917120000_AddClientVisitRequest")]
    public partial class AddClientVisitRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsClientVisit",
                table: "AttendanceDay",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ClientVisitRequest",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ClientName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ReverseGeocodedAddress = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SelfiePhotoUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Latitude = table.Column<double>(type: "REAL", nullable: false),
                    Longitude = table.Column<double>(type: "REAL", nullable: false),
                    AccuracyMeters = table.Column<double>(type: "REAL", nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    GpsTimestamp = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TimeVerified = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DecidedByEmployeeId = table.Column<int>(type: "INTEGER", nullable: true),
                    DecidedByName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DecisionNote = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientVisitRequest", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClientVisitRequest_EmployeeId_Date",
                table: "ClientVisitRequest",
                columns: new[] { "EmployeeId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_ClientVisitRequest_Status",
                table: "ClientVisitRequest",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClientVisitRequest");

            migrationBuilder.DropColumn(
                name: "IsClientVisit",
                table: "AttendanceDay");
        }
    }
}
