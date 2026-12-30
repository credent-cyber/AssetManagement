using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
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
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    ManagerEmployeeId = table.Column<int>(type: "int", nullable: true),
                    Type = table.Column<int>(type: "int", nullable: false),
                    ReasonCategory = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reason = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SubmittedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RequestedLwd = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    NoticeDays = table.Column<int>(type: "int", nullable: false),
                    ApprovedLwd = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    HrNote = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CompletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CompletedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConcurrencyToken = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExitClearanceItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ExitCaseId = table.Column<int>(type: "int", nullable: false),
                    Team = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Mandatory = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DueDate = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AllocationId = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Remark = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Condition = table.Column<int>(type: "int", nullable: true),
                    RecoveryAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    DecidedBy = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DecidedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExitChecklistTemplateItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Team = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Mandatory = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    IsActive = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    DueDaysFromAcceptance = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExitChecklistTemplateItem", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ExitCaseEvent",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    ExitCaseId = table.Column<int>(type: "int", nullable: false),
                    Timestamp = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ActorId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ActorName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EventType = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Summary = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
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
                })
                .Annotation("MySql:CharSet", "utf8mb4");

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
INSERT INTO `ExitChecklistTemplateItem` (`Id`, `Team`, `Title`, `Description`, `Mandatory`, `IsActive`, `SortOrder`, `DueDaysFromAcceptance`)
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
