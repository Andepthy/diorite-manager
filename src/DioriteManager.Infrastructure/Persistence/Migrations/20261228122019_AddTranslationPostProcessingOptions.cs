using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTranslationPostProcessingOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TranslationCustomReplacements",
                table: "DownloadJobs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TranslationCustomReplacementsEnabled",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TranslationSanitizeEnabled",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "TranslationTraditionalToSimplifiedEnabled",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TranslationCustomReplacements",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationCustomReplacementsEnabled",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationSanitizeEnabled",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationTraditionalToSimplifiedEnabled",
                table: "DownloadJobs");
        }
    }
}
