using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <inheritdoc />
    public partial class AddPayrollModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PayrollLine",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PayrollRunId = table.Column<int>(type: "INTEGER", nullable: false),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EmployeeName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    EmployeeCode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Department = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Designation = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    MonthlyCtc = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Basic = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Hra = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Conveyance = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Gratuity = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EmployeePf = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EmployerPf = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    GrossMonthly = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    WorkingDays = table.Column<int>(type: "INTEGER", nullable: false),
                    PayableDays = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    LopDays = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    PresentDays = table.Column<int>(type: "INTEGER", nullable: false),
                    PaidLeaveDays = table.Column<int>(type: "INTEGER", nullable: false),
                    HalfDays = table.Column<int>(type: "INTEGER", nullable: false),
                    AbsentDays = table.Column<int>(type: "INTEGER", nullable: false),
                    EarnedBasic = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EarnedHra = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EarnedConveyance = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    EarnedGross = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    LopAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    TotalDeductions = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    NetPay = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollLine", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PayrollRun",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<int>(type: "INTEGER", nullable: false),
                    CompanyCode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    WorkingDays = table.Column<int>(type: "INTEGER", nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    GeneratedBy = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    FinalisedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FinalisedBy = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalaryStructure",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    MonthlyCtc = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    BasicOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    HraOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    ConveyanceOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    GratuityOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    EmployeePfOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    EmployerPfOverride = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalaryStructure", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollLine_PayrollRunId_EmployeeId",
                table: "PayrollLine",
                columns: new[] { "PayrollRunId", "EmployeeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayrollRun_Year_Month_CompanyCode",
                table: "PayrollRun",
                columns: new[] { "Year", "Month", "CompanyCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalaryStructure_EmployeeId_EffectiveFrom",
                table: "SalaryStructure",
                columns: new[] { "EmployeeId", "EffectiveFrom" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PayrollLine");

            migrationBuilder.DropTable(
                name: "PayrollRun");

            migrationBuilder.DropTable(
                name: "SalaryStructure");
        }
    }
}
