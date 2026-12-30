using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.Migrations.App
{
    /// <inheritdoc />
    public partial class AddEventImageUrl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImageUrl",
                table: "CompanyEvent",
                type: "TEXT",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImageUrl",
                table: "CompanyEvent");
        }
    }
}
