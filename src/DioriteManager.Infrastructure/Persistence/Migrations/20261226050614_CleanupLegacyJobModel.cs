using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CleanupLegacyJobModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preserve legacy single-stage jobs as ordinary one-step tasks before
            // removing the discriminator column. Old step-log paths are discarded;
            // every task already has one complete log at DownloadJobs.LogPath.
            migrationBuilder.Sql(
                """
                INSERT INTO JobSteps
                    (Id, JobId, StepType, Sequence, Status, ToolName, ExitCode, ErrorSummary, LogPath, StartedAtUtc, FinishedAtUtc)
                SELECT
                    j.Id,
                    j.Id,
                    CASE j.Kind WHEN 1 THEN 1 ELSE 0 END,
                    0,
                    CASE j.Status
                        WHEN 2 THEN 1
                        WHEN 3 THEN 1
                        WHEN 4 THEN 2
                        WHEN 5 THEN 3
                        WHEN 6 THEN 4
                        WHEN 7 THEN 5
                        ELSE 0
                    END,
                    CASE j.Kind WHEN 1 THEN 'faster-whisper-xxl' ELSE 'yt-dlp' END,
                    j.ExitCode,
                    j.ErrorSummary,
                    NULL,
                    j.StartedAtUtc,
                    j.FinishedAtUtc
                FROM DownloadJobs AS j
                WHERE j.Kind IN (0, 1)
                  AND NOT EXISTS (SELECT 1 FROM JobSteps AS s WHERE s.JobId = j.Id);

                DELETE FROM DownloadJobs
                WHERE Kind = 2
                  AND NOT EXISTS (SELECT 1 FROM JobSteps AS s WHERE s.JobId = DownloadJobs.Id);
                """);

            migrationBuilder.DropColumn(
                name: "LogPath",
                table: "JobSteps");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "DownloadJobs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LogPath",
                table: "JobSteps",
                type: "TEXT",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }
    }
}
