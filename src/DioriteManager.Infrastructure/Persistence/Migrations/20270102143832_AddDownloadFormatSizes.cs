using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDownloadFormatSizes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Options_AudioFormatSizeBytes",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Options_VideoFormatSizeBytes",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Options_AudioFormatSizeBytes",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "Options_VideoFormatSizeBytes",
                table: "DownloadJobs");
        }
    }
}
