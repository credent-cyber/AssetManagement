using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <summary>
    /// Accrual + carry-forward configuration on leave types, a stored carry-forward figure on the
    /// per-employee balance, and an optional supporting-file attachment on a request. All additive;
    /// defaults preserve today's behaviour (upfront entitlement, no carry-forward, no attachment).
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20260718130000_AddLeaveAccrualAndAttachments")]
    public partial class AddLeaveAccrualAndAttachments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AccrualMethod",
                table: "LeaveType",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "AllowCarryForward",
                table: "LeaveType",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "MaxCarryForwardDays",
                table: "LeaveType",
                type: "decimal(6,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CarryForwardDays",
                table: "LeaveBalance",
                type: "decimal(6,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "AttachmentFileName",
                table: "LeaveRequest",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttachmentPath",
                table: "LeaveRequest",
                type: "TEXT",
                maxLength: 400,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "AccrualMethod", table: "LeaveType");
            migrationBuilder.DropColumn(name: "AllowCarryForward", table: "LeaveType");
            migrationBuilder.DropColumn(name: "MaxCarryForwardDays", table: "LeaveType");
            migrationBuilder.DropColumn(name: "CarryForwardDays", table: "LeaveBalance");
            migrationBuilder.DropColumn(name: "AttachmentFileName", table: "LeaveRequest");
            migrationBuilder.DropColumn(name: "AttachmentPath", table: "LeaveRequest");
        }
    }
}
