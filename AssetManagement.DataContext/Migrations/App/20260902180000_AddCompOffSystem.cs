using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20260902180000_AddCompOffSystem")]
    public partial class AddCompOffSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompOffCredit",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EarnedDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    UsedAmount = table.Column<decimal>(type: "TEXT", nullable: false),
                    ExpiryDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    IsUsed = table.Column<bool>(type: "INTEGER", nullable: false),
                    AttendanceDayId = table.Column<int>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompOffCredit", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompOffCredit_Employee_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employee",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CompOffCreditUsage",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompOffCreditId = table.Column<int>(type: "INTEGER", nullable: false),
                    LeaveRequestId = table.Column<int>(type: "INTEGER", nullable: false),
                    AmountUsed = table.Column<decimal>(type: "TEXT", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompOffCreditUsage", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompOffCreditUsage_CompOffCredit_CompOffCreditId",
                        column: x => x.CompOffCreditId,
                        principalTable: "CompOffCredit",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CompOffCreditUsage_LeaveRequest_LeaveRequestId",
                        column: x => x.LeaveRequestId,
                        principalTable: "LeaveRequest",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompOffCredit_EmployeeId",
                table: "CompOffCredit",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_CompOffCreditUsage_CompOffCreditId",
                table: "CompOffCreditUsage",
                column: "CompOffCreditId");

            migrationBuilder.CreateIndex(
                name: "IX_CompOffCreditUsage_LeaveRequestId",
                table: "CompOffCreditUsage",
                column: "LeaveRequestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompOffCreditUsage");

            migrationBuilder.DropTable(
                name: "CompOffCredit");
        }
    }
}
