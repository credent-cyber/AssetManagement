using System;
using AssetManagement.DataContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AssetManagement.DataContext.MySqlMigrations.Migrations.App
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261103120000_AddPollsToAnnouncements")]
    public partial class AddPollsToAnnouncements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CompanyCode",
                table: "Announcement",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PollClosingDate",
                table: "Announcement",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Type",
                table: "Announcement",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AnnouncementPollOption",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    AnnouncementId = table.Column<int>(type: "int", nullable: false),
                    Text = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnouncementPollOption", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AnnouncementPollOption_Announcement_AnnouncementId",
                        column: x => x.AnnouncementId,
                        principalTable: "Announcement",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AnnouncementPollVote",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    AnnouncementId = table.Column<int>(type: "int", nullable: false),
                    PollOptionId = table.Column<int>(type: "int", nullable: false),
                    UserEmail = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false),
                    EmployeeId = table.Column<int>(type: "int", nullable: true),
                    VotedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnnouncementPollVote", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AnnouncementPollVote_Announcement_AnnouncementId",
                        column: x => x.AnnouncementId,
                        principalTable: "Announcement",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnnouncementPollOption_AnnouncementId",
                table: "AnnouncementPollOption",
                column: "AnnouncementId");

            migrationBuilder.CreateIndex(
                name: "IX_AnnouncementPollVote_AnnouncementId",
                table: "AnnouncementPollVote",
                column: "AnnouncementId");

            migrationBuilder.CreateIndex(
                name: "IX_AnnouncementPollVote_AnnouncementId_UserEmail",
                table: "AnnouncementPollVote",
                columns: new[] { "AnnouncementId", "UserEmail" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnnouncementPollVote_PollOptionId",
                table: "AnnouncementPollVote",
                column: "PollOptionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AnnouncementPollVote");

            migrationBuilder.DropTable(
                name: "AnnouncementPollOption");

            migrationBuilder.DropColumn(
                name: "CompanyCode",
                table: "Announcement");

            migrationBuilder.DropColumn(
                name: "PollClosingDate",
                table: "Announcement");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "Announcement");
        }
    }
}

