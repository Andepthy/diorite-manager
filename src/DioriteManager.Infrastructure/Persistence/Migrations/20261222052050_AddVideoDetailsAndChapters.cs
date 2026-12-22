using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoDetailsAndChapters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Videos",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DetailsUpdatedAtUtc",
                table: "Videos",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PublishedDate",
                table: "Videos",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VideoChapters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    StartTime = table.Column<TimeSpan>(type: "TEXT", nullable: false),
                    EndTime = table.Column<TimeSpan>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VideoChapters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VideoChapters_Videos_VideoId",
                        column: x => x.VideoId,
                        principalTable: "Videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VideoChapters_VideoId_Position",
                table: "VideoChapters",
                columns: new[] { "VideoId", "Position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VideoChapters");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Videos");

            migrationBuilder.DropColumn(
                name: "DetailsUpdatedAtUtc",
                table: "Videos");

            migrationBuilder.DropColumn(
                name: "PublishedDate",
                table: "Videos");
        }
    }
}
