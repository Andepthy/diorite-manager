using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTranslationWorkflowOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TranslationApiBase",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TranslationBatchSize",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranslationModel",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranslationOutputPath",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TranslationProfileId",
                table: "DownloadJobs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranslationProfileName",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranslationPrompt",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 16000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranslationTargetLanguage",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TranslationThreadCount",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TranslationApiBase",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationBatchSize",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationModel",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationOutputPath",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationProfileId",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationProfileName",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationPrompt",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationTargetLanguage",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "TranslationThreadCount",
                table: "DownloadJobs");
        }
    }
}
