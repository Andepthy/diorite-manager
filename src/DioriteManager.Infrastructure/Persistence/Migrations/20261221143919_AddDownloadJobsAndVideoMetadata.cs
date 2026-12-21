using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDownloadJobsAndVideoMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomPlaceholder",
                table: "PlaylistItems",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DownloadProgressPercent",
                table: "PlaylistItems",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EtaText",
                table: "PlaylistItems",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCodeCustom",
                table: "PlaylistItems",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DownloadJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlaylistId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlaylistItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Options_DownloadVideo = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options_DownloadThumbnail = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options_DownloadDescription = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options_IncludeVideoStream = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options_VideoCodec = table.Column<int>(type: "INTEGER", nullable: false),
                    Options_VideoQuality = table.Column<int>(type: "INTEGER", nullable: false),
                    Options_IncludeAudioStream = table.Column<bool>(type: "INTEGER", nullable: false),
                    Options_AudioCodec = table.Column<int>(type: "INTEGER", nullable: false),
                    Options_AudioQuality = table.Column<int>(type: "INTEGER", nullable: false),
                    ProgressPercent = table.Column<double>(type: "REAL", nullable: true),
                    EtaText = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ErrorSummary = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    LogPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    AttemptNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedAtUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    FinishedAtUtc = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DownloadJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DownloadJobs_PlaylistItems_PlaylistItemId",
                        column: x => x.PlaylistItemId,
                        principalTable: "PlaylistItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DownloadJobs_Videos_VideoId",
                        column: x => x.VideoId,
                        principalTable: "Videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DownloadJobs_PlaylistId_CreatedAtUtc",
                table: "DownloadJobs",
                columns: new[] { "PlaylistId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DownloadJobs_PlaylistItemId",
                table: "DownloadJobs",
                column: "PlaylistItemId");

            migrationBuilder.CreateIndex(
                name: "IX_DownloadJobs_Status",
                table: "DownloadJobs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_DownloadJobs_VideoId",
                table: "DownloadJobs",
                column: "VideoId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DownloadJobs");

            migrationBuilder.DropColumn(
                name: "CustomPlaceholder",
                table: "PlaylistItems");

            migrationBuilder.DropColumn(
                name: "DownloadProgressPercent",
                table: "PlaylistItems");

            migrationBuilder.DropColumn(
                name: "EtaText",
                table: "PlaylistItems");

            migrationBuilder.DropColumn(
                name: "IsCodeCustom",
                table: "PlaylistItems");
        }
    }
}
