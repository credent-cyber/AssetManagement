using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.Auth
{
    /// <summary>
    /// Per-user Microsoft SSO permission. New column defaults to false (allow-list model), but any
    /// account that already has an external login is switched on so no current SSO user is locked
    /// out by the tightening.
    /// </summary>
    [DbContext(typeof(AuthDbContext))]
    [Migration("20260718120000_AddSsoLoginFlag")]
    public partial class AddSsoLoginFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowSsoLogin",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(
                "UPDATE \"AspNetUsers\" SET \"AllowSsoLogin\" = 1 " +
                "WHERE \"Id\" IN (SELECT \"UserId\" FROM \"AspNetUserLogins\");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowSsoLogin",
                table: "AspNetUsers");
        }
    }
}
