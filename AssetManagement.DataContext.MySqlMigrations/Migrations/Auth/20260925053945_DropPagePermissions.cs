using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.Auth
{
    /// <summary>
    /// Drops the PagePermissions table. Grants moved to RolePermissions in July; the startup seeder
    /// carried every page grant across while RolePermissions was still empty, and nothing has read
    /// or written the table since. Down recreates it empty — the rows themselves are only in the
    /// pre-deploy backup.
    /// </summary>
    [DbContext(typeof(AuthDbContext))]
    [Migration("20260925053945_DropPagePermissions")]
    public partial class DropPagePermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PagePermissions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PagePermissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "binary(16)", nullable: false),
                    ApplicationRoleId = table.Column<Guid>(type: "binary(16)", nullable: false),
                    PageName = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CanView = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CanEdit = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    HasFullAccess = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PagePermissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PagePermissions_AspNetRoles_ApplicationRoleId",
                        column: x => x.ApplicationRoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_PagePermissions_ApplicationRoleId",
                table: "PagePermissions",
                column: "ApplicationRoleId");
        }
    }
}
