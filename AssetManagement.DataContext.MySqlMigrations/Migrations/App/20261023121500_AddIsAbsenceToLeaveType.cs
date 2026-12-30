using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261023121500_AddIsAbsenceToLeaveType")]
    public partial class AddIsAbsenceToLeaveType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsAbsence",
                table: "LeaveType",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql("UPDATE LeaveType SET IsAbsence = 0 WHERE Code = 'WFH' OR Name = 'Work From Home';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsAbsence",
                table: "LeaveType");
        }
    }
}
