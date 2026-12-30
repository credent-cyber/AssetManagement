using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20260926100000_AddExitModule")]
    public partial class AddExitModule : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExitCase",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ManagerEmployeeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    ReasonCategory = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RequestedLwd = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NoticeDays = table.Column<int>(type: "INTEGER", nullable: false),
                    ApprovedLwd = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    HrNote = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CompletedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExitCase", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExitCase_Employee_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employee",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExitCase_Employee_ManagerEmployeeId",
                        column: x => x.ManagerEmployeeId,
                        principalTable: "Employee",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExitClearanceItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExitCaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    Team = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Mandatory = table.Column<bool>(type: "INTEGER", nullable: false),
                    DueDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AllocationId = table.Column<int>(type: "INTEGER", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Remark = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Condition = table.Column<int>(type: "INTEGER", nullable: true),
                    RecoveryAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    DecidedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExitClearanceItem", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExitClearanceItem_ExitCase_ExitCaseId",
                        column: x => x.ExitCaseId,
                        principalTable: "ExitCase",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExitChecklistTemplateItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Team = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Mandatory = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    DueDaysFromAcceptance = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExitChecklistTemplateItem", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExitCaseEvent",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExitCaseId = table.Column<int>(type: "INTEGER", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActorId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ActorName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    EventType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExitCaseEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExitCaseEvent_ExitCase_ExitCaseId",
                        column: x => x.ExitCaseId,
                        principalTable: "ExitCase",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExitCase_EmployeeId",
                table: "ExitCase",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ExitCase_ManagerEmployeeId",
                table: "ExitCase",
                column: "ManagerEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ExitCase_Status",
                table: "ExitCase",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ExitClearanceItem_ExitCaseId_Team",
                table: "ExitClearanceItem",
                columns: new[] { "ExitCaseId", "Team" });

            migrationBuilder.CreateIndex(
                name: "IX_ExitClearanceItem_Status",
                table: "ExitClearanceItem",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ExitChecklistTemplateItem_Team_IsActive",
                table: "ExitChecklistTemplateItem",
                columns: new[] { "Team", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_ExitCaseEvent_ExitCaseId_Timestamp",
                table: "ExitCaseEvent",
                columns: new[] { "ExitCaseId", "Timestamp" });

            // Seed default checklist templates
            migrationBuilder.Sql(@"
INSERT INTO ExitChecklistTemplateItem (Id, Team, Title, Description, Mandatory, IsActive, SortOrder, DueDaysFromAcceptance)
VALUES
(1, 1, 'Handover of responsibilities & project documentation', 'Ensure knowledge transfer and documentation is shared with team.', 1, 1, 1, NULL),
(2, 1, 'Reassign direct reports & team hierarchy', 'Transfer reporting line of all direct reportees to new manager.', 1, 1, 2, NULL),
(3, 1, 'Clear pending approvals & requests', 'Approve or reassign all pending leave/regularization/tickets.', 1, 1, 3, NULL),
(4, 2, 'Asset return & physical condition check', 'Inspect and reclaim allocated laptop, accessories, and peripherals.', 1, 1, 1, NULL),
(5, 2, 'Revoke Microsoft 365, Email & Teams access', 'Block sign-in and remove active session tokens.', 1, 1, 2, NULL),
(6, 2, 'Revoke internal portals, VPN & SaaS credentials', 'Deactivate application user and revoke directory access.', 1, 1, 3, NULL),
(7, 2, 'Backup mailbox & user personal drive data', 'Archive critical work files if required.', 0, 1, 4, NULL),
(8, 3, 'Reconcile salary advances & company loans', 'Check ledger for outstanding advance balance.', 1, 1, 1, NULL),
(9, 3, 'Settle pending expense reimbursements', 'Process any approved business expense claims.', 1, 1, 2, NULL),
(10, 3, 'Calculate asset damage or notice buyout recovery', 'Determine deductions for damaged/missing assets or short notice.', 1, 1, 3, NULL),
(11, 3, 'Full & Final (F&F) settlement statement approval', 'Finalize net payable/recoverable computation.', 1, 1, 4, NULL),
(12, 4, 'Conduct exit interview & feedback form', 'Hold exit discussion and archive feedback comments.', 1, 1, 1, NULL),
(13, 4, 'Collect company ID card, access fob & office keys', 'Reclaim physical access items.', 1, 1, 2, NULL),
(14, 4, 'Reconcile leave balance & calculate encashment', 'Review earned leaves available for encashment or notice adjustment.', 1, 1, 3, NULL),
(15, 4, 'Issue relieving letter and work experience certificate', 'Generate official certificate upon full clearance.', 1, 1, 4, NULL);
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ExitCaseEvent");
            migrationBuilder.DropTable(name: "ExitClearanceItem");
            migrationBuilder.DropTable(name: "ExitChecklistTemplateItem");
            migrationBuilder.DropTable(name: "ExitCase");
        }
    }
}
