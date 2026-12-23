using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTranscriptionJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TranscriptionOutputPath",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TranscriptionUseBatched",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TranscriptionVadFilter",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Kind",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranscriptionOutputPath",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranscriptionUseBatched",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranscriptionVadFilter",
                table: "DownloadJobs");
        }
    }
}
