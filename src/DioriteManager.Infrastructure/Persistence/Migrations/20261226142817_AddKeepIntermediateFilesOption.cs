using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DioriteManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddKeepIntermediateFilesOption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Options_KeepIntermediateFiles",
                table: "DownloadJobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Options_KeepIntermediateFiles",
                table: "DownloadJobs");
        }
    }
}
