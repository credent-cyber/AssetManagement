using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    /// <summary>
    /// AddWorkingDayOverride and AddCompOffSystem were written by hand rather than scaffolded, so
    /// they created the three comp-off tables but not the indexes and foreign keys the model
    /// declares. Without them a CompOffCreditUsage can outlive the credit or leave request it
    /// points at, the cascade the model expects never fires in the database, and every lookup of an
    /// employee's credits is a full table scan.
    ///
    /// This adds only what those two migrations left out; the tables themselves already exist.
    /// </summary>
    public partial class AddCompOffKeysAndIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The indexes come first: MySQL requires an index on the referencing column before it
            // will accept the foreign key.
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

            migrationBuilder.AddForeignKey(
                name: "FK_CompOffCredit_Employee_EmployeeId",
                table: "CompOffCredit",
                column: "EmployeeId",
                principalTable: "Employee",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_CompOffCreditUsage_CompOffCredit_CompOffCreditId",
                table: "CompOffCreditUsage",
                column: "CompOffCreditId",
                principalTable: "CompOffCredit",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_CompOffCreditUsage_LeaveRequest_LeaveRequestId",
                table: "CompOffCreditUsage",
                column: "LeaveRequestId",
                principalTable: "LeaveRequest",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CompOffCreditUsage_LeaveRequest_LeaveRequestId",
                table: "CompOffCreditUsage");

            migrationBuilder.DropForeignKey(
                name: "FK_CompOffCreditUsage_CompOffCredit_CompOffCreditId",
                table: "CompOffCreditUsage");

            migrationBuilder.DropForeignKey(
                name: "FK_CompOffCredit_Employee_EmployeeId",
                table: "CompOffCredit");

            migrationBuilder.DropIndex(
                name: "IX_CompOffCreditUsage_LeaveRequestId",
                table: "CompOffCreditUsage");

            migrationBuilder.DropIndex(
                name: "IX_CompOffCreditUsage_CompOffCreditId",
                table: "CompOffCreditUsage");

            migrationBuilder.DropIndex(
                name: "IX_CompOffCredit_EmployeeId",
                table: "CompOffCredit");
        }
    }
}
