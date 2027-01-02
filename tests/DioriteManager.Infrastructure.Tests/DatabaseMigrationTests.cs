using DioriteManager.Application.Data;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class DatabaseMigrationTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-migration-tests-{Guid.NewGuid():N}");

    private readonly string _databasePath;
    private readonly ServiceProvider _provider;

    public DatabaseMigrationTests()
    {
        _databasePath = Path.Combine(_tempDirectory, "database", "diorite-manager.db");
        var services = new ServiceCollection();
        services.AddDioriteInfrastructure(options => options.DatabasePath = _databasePath);
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task LatestMigration_RemovesTemplateLibraryAndAddsTranscriptionOptions()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Templates';";
            Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync()));
        }

        var jobColumns = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info('DownloadJobs');";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                jobColumns.Add(reader.GetString(1));
            }
        }

        Assert.Contains("TranscriptionModel", jobColumns);
        Assert.Contains("TranscriptionLanguage", jobColumns);
        Assert.Contains("Options_KeepIntermediateFiles", jobColumns);
        Assert.Contains("TranslationCustomReplacementsEnabled", jobColumns);
        Assert.Contains("TranslationSanitizeEnabled", jobColumns);
        Assert.Contains("TranslationTraditionalToSimplifiedEnabled", jobColumns);
        Assert.Contains("TranslationCustomReplacements", jobColumns);
        Assert.Contains("Options_VideoFormatSizeBytes", jobColumns);
        Assert.Contains("Options_AudioFormatSizeBytes", jobColumns);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task CleanupLegacyJobModel_BackfillsSingleStageJobsAndDropsLegacyColumns()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.GetService<IMigrator>().MigrateAsync(
                "20261224101251_RemoveTemplateLibraryAndExtendTranscriptionOptions");
        }

        var legacyDownloadId = Guid.NewGuid();
        var legacyTranscriptionId = Guid.NewGuid();
        var orphanWorkflowId = Guid.NewGuid();
        var modernWorkflowId = Guid.NewGuid();
        var modernStepId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 26, 5, 0, 0, TimeSpan.Zero);

        await using (var context = await factory.CreateDbContextAsync())
        {
            var playlist = new Playlist
            {
                Id = Guid.NewGuid(),
                Name = "Migration fixture",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            context.Playlists.Add(playlist);
            var items = new List<PlaylistItem>();
            for (var index = 0; index < 4; index++)
            {
                var video = new Video
                {
                    Id = Guid.NewGuid(),
                    ExternalId = $"legacy-video-{index}",
                    Title = $"Legacy video {index}"
                };
                var item = new PlaylistItem
                {
                    Id = Guid.NewGuid(),
                    PlaylistId = playlist.Id,
                    VideoId = video.Id,
                    Video = video,
                    Code = (index + 1).ToString("D2"),
                    Position = index + 1,
                    AddedAtUtc = now
                };
                items.Add(item);
                context.Videos.Add(video);
                context.PlaylistItems.Add(item);
            }

            DownloadJob Job(Guid id, PlaylistItem item, DownloadJobStatus status) => new()
            {
                Id = id,
                PlaylistId = playlist.Id,
                PlaylistItemId = item.Id,
                VideoId = item.VideoId,
                Status = status,
                AttemptNumber = 1,
                CreatedAtUtc = now,
                StartedAtUtc = now.AddSeconds(1),
                FinishedAtUtc = now.AddSeconds(5),
                ExitCode = 0
            };

            context.DownloadJobs.AddRange(
                Job(legacyDownloadId, items[0], DownloadJobStatus.Completed),
                Job(legacyTranscriptionId, items[1], DownloadJobStatus.Completed),
                Job(orphanWorkflowId, items[2], DownloadJobStatus.Completed),
                Job(modernWorkflowId, items[3], DownloadJobStatus.Completed));
            context.JobSteps.Add(new JobStep
            {
                Id = modernStepId,
                JobId = modernWorkflowId,
                StepType = JobStepType.Download,
                Sequence = 0,
                Status = JobStepStatus.Succeeded,
                ToolName = "yt-dlp",
                ExitCode = 0,
                StartedAtUtc = now.AddSeconds(1),
                FinishedAtUtc = now.AddSeconds(5)
            });
            // The test seeds with the current EF model while the physical schema is at an
            // older migration. Temporarily provide the newest mapped columns so the
            // insert succeeds, then remove it to restore the pre-migration schema.
            var newerColumns = new[]
            {
                "ALTER TABLE DownloadJobs ADD COLUMN Options_KeepIntermediateFiles INTEGER NOT NULL DEFAULT 0;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationProfileId TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationProfileName TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationApiBase TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationModel TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationBatchSize INTEGER NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationThreadCount INTEGER NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationTargetLanguage TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationPrompt TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationOutputPath TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationCustomReplacementsEnabled INTEGER NOT NULL DEFAULT 0;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationSanitizeEnabled INTEGER NOT NULL DEFAULT 0;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationTraditionalToSimplifiedEnabled INTEGER NOT NULL DEFAULT 0;",
                "ALTER TABLE DownloadJobs ADD COLUMN TranslationCustomReplacements TEXT NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN VideoProgressPercent REAL NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN AudioProgressPercent REAL NULL;",
                "ALTER TABLE PlaylistItems ADD COLUMN VideoProgressPercent REAL NULL;",
                "ALTER TABLE PlaylistItems ADD COLUMN AudioProgressPercent REAL NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN Options_VideoFormatSizeBytes INTEGER NULL;",
                "ALTER TABLE DownloadJobs ADD COLUMN Options_AudioFormatSizeBytes INTEGER NULL;"
            };
            foreach (var statement in newerColumns)
            {
                await context.Database.ExecuteSqlRawAsync(statement);
            }
            await context.SaveChangesAsync();
            foreach (var statement in new[]
                     {
                         "ALTER TABLE DownloadJobs DROP COLUMN Options_KeepIntermediateFiles;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationProfileId;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationProfileName;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationApiBase;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationModel;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationBatchSize;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationThreadCount;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationTargetLanguage;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationPrompt;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationOutputPath;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationCustomReplacementsEnabled;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationSanitizeEnabled;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationTraditionalToSimplifiedEnabled;",
                         "ALTER TABLE DownloadJobs DROP COLUMN TranslationCustomReplacements;",
                         "ALTER TABLE DownloadJobs DROP COLUMN VideoProgressPercent;",
                         "ALTER TABLE DownloadJobs DROP COLUMN AudioProgressPercent;",
                         "ALTER TABLE PlaylistItems DROP COLUMN VideoProgressPercent;",
                         "ALTER TABLE PlaylistItems DROP COLUMN AudioProgressPercent;",
                         "ALTER TABLE DownloadJobs DROP COLUMN Options_VideoFormatSizeBytes;",
                         "ALTER TABLE DownloadJobs DROP COLUMN Options_AudioFormatSizeBytes;"
                     })
            {
                await context.Database.ExecuteSqlRawAsync(statement);
            }
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE DownloadJobs SET Kind = 1 WHERE Id = {legacyTranscriptionId}");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE DownloadJobs SET Kind = 2 WHERE Id = {orphanWorkflowId}");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE DownloadJobs SET Kind = 2 WHERE Id = {modernWorkflowId}");
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.MigrateAsync();
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            var steps = await context.JobSteps.AsNoTracking().OrderBy(step => step.Sequence).ToListAsync();
            var downloadStep = Assert.Single(steps, step => step.JobId == legacyDownloadId);
            Assert.Equal(JobStepType.Download, downloadStep.StepType);
            Assert.Equal(JobStepStatus.Succeeded, downloadStep.Status);
            Assert.Equal("yt-dlp", downloadStep.ToolName);
            var transcriptionStep = Assert.Single(steps, step => step.JobId == legacyTranscriptionId);
            Assert.Equal(JobStepType.Transcribe, transcriptionStep.StepType);
            Assert.Equal(JobStepStatus.Succeeded, transcriptionStep.Status);
            Assert.Equal("faster-whisper-xxl", transcriptionStep.ToolName);
            Assert.DoesNotContain(steps, step => step.JobId == orphanWorkflowId);
            Assert.Equal(modernStepId, Assert.Single(steps, step => step.JobId == modernWorkflowId).Id);

            Assert.False(await context.DownloadJobs.AnyAsync(job => job.Id == orphanWorkflowId));
            Assert.True(await context.DownloadJobs.AnyAsync(job => job.Id == modernWorkflowId));
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            await using var connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM pragma_table_info('DownloadJobs') WHERE name = 'Kind' " +
                "UNION ALL SELECT COUNT(*) FROM pragma_table_info('JobSteps') WHERE name = 'LogPath';";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0L, Convert.ToInt64(reader.GetValue(0)));
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0L, Convert.ToInt64(reader.GetValue(0)));
        }
    }

    [Fact]
    public async Task AppDataVersionLedger_InitializesLegacyDataAndRejectsNewerVersions()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        var upgrader = _provider.GetRequiredService<IAppDataUpgradeService>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            var state = await context.AppDataStates.SingleAsync();
            Assert.Equal(AppDataVersion.Current, state.DataVersion);
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            var state = await context.AppDataStates.SingleAsync();
            state.DataVersion = 0;
            await context.SaveChangesAsync();
        }

        var upgraded = await upgrader.EnsureCurrentAsync();

        Assert.Equal(0, upgraded.FromVersion);
        Assert.Equal(AppDataVersion.Current, upgraded.ToVersion);
        await using (var context = await factory.CreateDbContextAsync())
        {
            Assert.Equal(AppDataVersion.Current, (await context.AppDataStates.SingleAsync()).DataVersion);
        }

        await using (var context = await factory.CreateDbContextAsync())
        {
            var state = await context.AppDataStates.SingleAsync();
            state.DataVersion = AppDataVersion.Current + 1;
            await context.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => upgrader.EnsureCurrentAsync());
    }
}
