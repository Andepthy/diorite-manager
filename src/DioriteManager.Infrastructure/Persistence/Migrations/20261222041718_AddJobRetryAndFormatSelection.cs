using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobRetryAndFormatSelection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExitCode",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Options_AudioFormatId",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Options_VideoFormatId",
                table: "DownloadJobs",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecoveryChecked",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "RetryOfJobId",
                table: "DownloadJobs",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExitCode",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "Options_AudioFormatId",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "Options_VideoFormatId",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "RecoveryChecked",
                table: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "RetryOfJobId",
                table: "DownloadJobs");
        }
    }
}
