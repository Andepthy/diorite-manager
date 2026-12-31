using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSplitDownloadProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "AudioProgressPercent",
                table: "PlaylistItems",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "VideoProgressPercent",
                table: "PlaylistItems",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "AudioProgressPercent",
                table: "DownloadJobs",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "VideoProgressPercent",
                table: "DownloadJobs",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AudioProgressPercent",
                table: "PlaylistItems");

            migrationBuilder.DropColumn(
                name: "VideoProgressPercent",
                table: "PlaylistItems");

            migrationBuilder.DropColumn(
                name: "AudioProgressPercent",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "VideoProgressPercent",
                table: "DownloadJobs");
        }
    }
}
