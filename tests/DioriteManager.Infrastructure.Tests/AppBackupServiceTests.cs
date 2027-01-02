using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DioriteManager.Application.Backups;
using DioriteManager.Application.Data;
using DioriteManager.Application.Settings;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class AppBackupServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private static readonly byte[] SeededThumbnailBytes =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03];

    [Fact]
    public async Task ExportImport_RestoresSelectedPlaylistsMetadataJobsAndTheirTaskLogs()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var unrelatedJobId = Guid.NewGuid();
        source.WriteLog("app-error.log", "app error");
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "job log");
        source.WriteLog(Path.Combine("jobs", $"{unrelatedJobId:N}.log"), "unrelated job log");
        source.WriteLog(Path.Combine("nested", "old.log"), "nested log");
        var backupPath = Path.Combine(source.Root, "exports", "all.dioritebackup");

        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId, seeded.SecondPlaylistId], IncludeLogs: true));

        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(2, export.PlaylistCount);
        Assert.Equal(1, export.LogFileCount);
        Assert.True(File.Exists(backupPath));
        using (var archive = ZipFile.OpenRead(backupPath))
        {
            Assert.Contains(archive.Entries, entry => entry.FullName == "backup.json");
            Assert.Contains(archive.Entries, entry => entry.FullName == $"thumbnails/{seeded.FirstPlaylistId:N}.jpg");
            Assert.Contains(archive.Entries, entry => entry.FullName == $"logs/jobs/{seeded.JobId:N}.log");
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName == "logs/app-error.log");
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName == "logs/nested/old.log");
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName == $"logs/jobs/{unrelatedJobId:N}.log");
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        Assert.Equal(2, import.PlaylistCount);
        Assert.Equal(1, import.LogFileCount);
        await using var db = await target.Factory.CreateDbContextAsync();
        var first = await db.Playlists
            .AsNoTracking()
            .Include(playlist => playlist.Items)
                .ThenInclude(item => item.Video)
                    .ThenInclude(video => video!.Chapters)
            .SingleAsync(playlist => playlist.Id == seeded.FirstPlaylistId);
        Assert.Equal("Alpha", first.Name);
        Assert.Equal("https://www.youtube.com/playlist?list=PLALPHA", first.SourceUrl);
        Assert.Equal(target.ThumbnailPath(seeded.FirstPlaylistId), first.ThumbnailPath);
        Assert.Equal(SeededThumbnailBytes, await File.ReadAllBytesAsync(first.ThumbnailPath!));
        var item = Assert.Single(first.Items);
        Assert.Equal("01", item.Code);
        Assert.Equal(PlaylistItemStatus.Completed, item.Status);
        Assert.Equal("Full description", item.Video!.Description);
        Assert.Equal(new DateOnly(2025, 1, 2), item.Video.PublishedDate);
        var chapter = Assert.Single(item.Video.Chapters);
        Assert.Equal("Opening", chapter.Title);
        var job = await db.DownloadJobs.AsNoTracking().SingleAsync(candidate => candidate.Id == seeded.JobId);
        Assert.Equal(first.Id, job.PlaylistId);
        Assert.Equal(DownloadJobStatus.Completed, job.Status);
        Assert.Equal(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log")), job.LogPath);
        var step = Assert.Single(await db.JobSteps.Where(candidate => candidate.JobId == job.Id).ToListAsync());
        Assert.Equal(JobStepType.Download, step.StepType);
        Assert.Equal(JobStepStatus.Succeeded, step.Status);
        Assert.Equal("job log", File.ReadAllText(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
        Assert.False(File.Exists(target.LogPath("app-error.log")));
        Assert.False(File.Exists(target.LogPath(Path.Combine("nested", "old.log"))));
        Assert.False(File.Exists(target.LogPath(Path.Combine("jobs", $"{unrelatedJobId:N}.log"))));
    }

    [Fact]
    public async Task Export_IncludesOnlyTaskLogsOfSelectedPlaylists()
    {
        await using var environment = await BackupEnvironment.CreateAsync();
        var seeded = await environment.SeedAsync();
        var secondItemId = Guid.NewGuid();
        var secondJobId = Guid.NewGuid();
        await using (var db = await environment.Factory.CreateDbContextAsync())
        {
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = secondItemId,
                PlaylistId = seeded.SecondPlaylistId,
                VideoId = seeded.VideoId,
                Code = "01",
                Position = 1,
                AddedAtUtc = Now
            });
            db.DownloadJobs.Add(new DownloadJob
            {
                Id = secondJobId,
                PlaylistId = seeded.SecondPlaylistId,
                PlaylistItemId = secondItemId,
                VideoId = seeded.VideoId,
                Status = DownloadJobStatus.Completed,
                CreatedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        environment.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "first job log");
        environment.WriteLog(Path.Combine("jobs", $"{secondJobId:N}.log"), "second job log");
        var backupPath = Path.Combine(environment.Root, "exports", "alpha-logs.dioritebackup");

        var export = await environment.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));

        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(1, export.LogFileCount);
        using var archive = ZipFile.OpenRead(backupPath);
        Assert.Contains(archive.Entries, entry => entry.FullName == $"logs/jobs/{seeded.JobId:N}.log");
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName == $"logs/jobs/{secondJobId:N}.log");
    }

    [Fact]
    public async Task Export_WithoutLogs_LeavesTaskLogPathsOutOfManifestAndImport()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "job log");
        var backupPath = Path.Combine(source.Root, "exports", "no-logs.dioritebackup");

        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));

        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(0, export.LogFileCount);
        using (var archive = ZipFile.OpenRead(backupPath))
        {
            Assert.DoesNotContain(
                archive.Entries,
                entry => entry.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase));
            var entry = Assert.Single(archive.Entries, candidate => candidate.FullName == "backup.json");
            using var reader = new StreamReader(entry.Open());
            using var manifest = JsonDocument.Parse(await reader.ReadToEndAsync());
            var job = Assert.Single(
                manifest.RootElement.GetProperty("playlists")[0].GetProperty("jobs").EnumerateArray());
            Assert.False(
                job.GetProperty("job").TryGetProperty("logPath", out var logPath) &&
                logPath.ValueKind != JsonValueKind.Null);
        }

        await using (var db = await source.Factory.CreateDbContextAsync())
        {
            var sourceJob = await db.DownloadJobs.AsNoTracking().SingleAsync(candidate => candidate.Id == seeded.JobId);
            Assert.Equal("old-path", sourceJob.LogPath);
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var importedJob = await db.DownloadJobs.SingleAsync();
            Assert.Equal(seeded.JobId, importedJob.Id);
            Assert.Null(importedJob.LogPath);
        }

        Assert.False(File.Exists(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
    }

    [Fact]
    public async Task Import_LegacyBackupWithoutLogs_DropsRecordedLogPath()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "job log");
        var exportPath = Path.Combine(source.Root, "exports", "legacy-no-logs.dioritebackup");
        var export = await source.Backups.ExportAsync(
            exportPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        string manifestJson;
        using (var archive = ZipFile.OpenRead(exportPath))
        {
            var entry = Assert.Single(archive.Entries, candidate => candidate.FullName == "backup.json");
            using var reader = new StreamReader(entry.Open());
            manifestJson = await reader.ReadToEndAsync();
        }

        var patchedManifest = manifestJson.Replace(
            "\"includesLogs\": true",
            "\"includesLogs\": false",
            StringComparison.Ordinal);
        Assert.NotEqual(manifestJson, patchedManifest);
        var legacyPath = Path.Combine(source.Root, "exports", "legacy-no-logs-patched.dioritebackup");
        using (var sourceArchive = ZipFile.OpenRead(exportPath))
        using (var targetArchive = ZipFile.Open(legacyPath, ZipArchiveMode.Create))
        {
            foreach (var entry in sourceArchive.Entries.Where(candidate =>
                         candidate.FullName != "backup.json" &&
                         !candidate.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)))
            {
                var copy = targetArchive.CreateEntry(entry.FullName);
                await using var input = entry.Open();
                await using var output = copy.Open();
                await input.CopyToAsync(output);
            }

            var manifestEntry = targetArchive.CreateEntry("backup.json");
            await using var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false));
            await writer.WriteAsync(patchedManifest);
        }

        var import = await target.Backups.ImportAsync(legacyPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        await using var db = await target.Factory.CreateDbContextAsync();
        var importedJob = await db.DownloadJobs.SingleAsync();
        Assert.Equal(seeded.JobId, importedJob.Id);
        Assert.Null(importedJob.LogPath);
    }

    [Fact]
    public async Task Import_WhenReferencedThumbnailIsMissing_LeavesDatabaseUntouched()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "missing-thumbnail.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Update))
        {
            var thumbnailEntry = archive.GetEntry($"thumbnails/{seeded.FirstPlaylistId:N}.jpg");
            Assert.NotNull(thumbnailEntry);
            thumbnailEntry.Delete();
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.False(import.IsSuccess);
        Assert.Contains("缺少播放列表缩略图文件", import.ErrorMessage);
        await using var db = await target.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Playlists.ToListAsync());
        Assert.False(File.Exists(target.ThumbnailPath(seeded.FirstPlaylistId)));
    }

    [Fact]
    public async Task Import_WhenThumbnailEntryIsUnreferenced_IsRejected()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "extra-thumbnail.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Update))
        {
            var extra = archive.CreateEntry($"thumbnails/{Guid.NewGuid():N}.jpg");
            await using var writer = new StreamWriter(extra.Open());
            await writer.WriteAsync("unexpected");
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.False(import.IsSuccess);
        Assert.Contains("无效或重复的缩略图条目", import.ErrorMessage);
        await using var db = await target.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Playlists.ToListAsync());
    }

    [Fact]
    public async Task Import_WhenAnyPlaylistConflicts_AbandonsWholeImport()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "source job log");
        var backupPath = Path.Combine(source.Root, "exports", "conflict.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId, seeded.SecondPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        target.WriteLog("app-error.log", "existing log");
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Playlists.Add(new Playlist
            {
                Id = Guid.NewGuid(),
                Name = "Beta",
                SourceUrl = "https://www.youtube.com/playlist?list=PLBETA",
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.False(import.IsSuccess);
        Assert.Contains("同名播放列表“Beta”", import.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            Assert.Equal(["Beta"], await db.Playlists.Select(playlist => playlist.Name).ToListAsync());
            Assert.Empty(await db.DownloadJobs.ToListAsync());
            Assert.Empty(await db.JobSteps.ToListAsync());
            Assert.Empty(await db.Videos.ToListAsync());
        }

        Assert.Equal("existing log", File.ReadAllText(target.LogPath("app-error.log")));
        Assert.False(File.Exists(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
    }

    [Fact]
    public async Task Import_WhenOrphanTaskLogExists_ReplacesItWithBackupLogAndKeepsOtherLogs()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "job log");
        var backupPath = Path.Combine(source.Root, "exports", "job-log.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(1, export.LogFileCount);

        // A deleted job leaves its log file behind; restoring the same job id replaces it.
        target.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "orphan job log");
        target.WriteLog("app-error.log", "local app log");

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        Assert.Equal(1, import.LogFileCount);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            Assert.Single(await db.Playlists.ToListAsync());
            Assert.Single(await db.DownloadJobs.ToListAsync());
        }

        Assert.Equal("job log", File.ReadAllText(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
        Assert.Equal("local app log", File.ReadAllText(target.LogPath("app-error.log")));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.Combine(target.Root, "logs"), "*", SearchOption.AllDirectories),
            path => path.EndsWith(".import-bak", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_IgnoresUnrelatedLogEntriesFromLegacyBackup()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "job log");
        var backupPath = Path.Combine(source.Root, "exports", "legacy-logs.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        // Older backups bundled every file under logs/; import validates but ignores entries
        // that are not task logs of jobs listed in the manifest.
        var unrelatedJobId = Guid.NewGuid();
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Update))
        {
            var appLog = archive.CreateEntry("logs/app-error.log");
            await using (var writer = new StreamWriter(appLog.Open()))
            {
                await writer.WriteAsync("legacy app log");
            }

            var unrelatedJobLog = archive.CreateEntry($"logs/jobs/{unrelatedJobId:N}.log");
            await using (var writer = new StreamWriter(unrelatedJobLog.Open()))
            {
                await writer.WriteAsync("legacy unrelated job log");
            }
        }

        target.WriteLog("app-error.log", "local app log");

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        Assert.Equal(1, import.LogFileCount);
        Assert.Equal("job log", File.ReadAllText(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
        Assert.Equal("local app log", File.ReadAllText(target.LogPath("app-error.log")));
        Assert.False(File.Exists(target.LogPath(Path.Combine("jobs", $"{unrelatedJobId:N}.log"))));
    }

    [Fact]
    public async Task Export_WithoutPlaylists_IsRejectedWithoutCreatingFile()
    {
        await using var environment = await BackupEnvironment.CreateAsync();
        var backupPath = Path.Combine(environment.Root, "empty.dioritebackup");

        var result = await environment.Backups.ExportAsync(
            backupPath,
            new BackupSelection([], IncludeLogs: true));

        Assert.False(result.IsSuccess);
        Assert.Contains("至少选择一个播放列表", result.ErrorMessage);
        Assert.False(File.Exists(backupPath));
    }

    [Fact]
    public async Task Import_ManifestWithoutPlaylists_IsRejected()
    {
        await using var environment = await BackupEnvironment.CreateAsync();
        var backupPath = Path.Combine(environment.Root, "logs-only.dioritebackup");
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("backup.json");
            await using var writer = new StreamWriter(entry.Open());
            await writer.WriteAsync(
                $$"""{"formatVersion":{{AppDataVersion.BackupFormatVersion}},"dataVersion":{{AppDataVersion.Current}},"includesLogs":true,"playlists":[]}""");
        }

        var result = await environment.Backups.ImportAsync(backupPath);

        Assert.False(result.IsSuccess);
        Assert.Contains("备份中没有播放列表", result.ErrorMessage);
        await using var db = await environment.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Playlists.ToListAsync());
    }

    [Fact]
    public async Task Import_ReplacesUnreferencedOrphanVideoWithSameIdentity()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "orphan.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        var orphanId = Guid.NewGuid();
        var orphanChapterId = Guid.NewGuid();
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Videos.Add(new Video
            {
                Id = orphanId,
                ExternalId = "backup-video",
                Title = "Old local orphan",
                Url = "https://www.youtube.com/watch?v=backup-video"
            });
            db.VideoChapters.Add(new VideoChapter
            {
                Id = orphanChapterId,
                VideoId = orphanId,
                Position = 0,
                Title = "Old orphan chapter",
                StartTime = TimeSpan.Zero
            });
            await db.SaveChangesAsync();
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var video = await db.Videos.AsNoTracking().SingleAsync();
            Assert.Equal(seeded.VideoId, video.Id);
            Assert.Equal("Backup video", video.Title);
            Assert.Equal("Full description", video.Description);
            Assert.Equal(seeded.FirstPlaylistId, (await db.Playlists.AsNoTracking().SingleAsync()).Id);
            Assert.DoesNotContain(await db.VideoChapters.AsNoTracking().ToListAsync(),
                chapter => chapter.Id == orphanChapterId);
            Assert.Single(await db.PlaylistItems.AsNoTracking().ToListAsync());
        }
    }

    [Fact]
    public async Task Import_StillRejectsSameVideoReferencedByAnotherPlaylist()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "referenced.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        var localPlaylistId = Guid.NewGuid();
        var localVideoId = Guid.NewGuid();
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Playlists.Add(new Playlist
            {
                Id = localPlaylistId,
                Name = "Other local playlist",
                SourceUrl = "https://www.youtube.com/playlist?list=PLOTHER",
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now
            });
            db.Videos.Add(new Video
            {
                Id = localVideoId,
                ExternalId = "backup-video",
                Title = "Locally referenced video",
                Url = "https://www.youtube.com/watch?v=backup-video"
            });
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = localPlaylistId,
                VideoId = localVideoId,
                Code = "01",
                Position = 1,
                AddedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.False(import.IsSuccess);
        Assert.Contains("已存在相同的视频", import.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            Assert.Equal(localVideoId, (await db.Videos.AsNoTracking().SingleAsync()).Id);
            Assert.Equal(localPlaylistId, (await db.Playlists.AsNoTracking().SingleAsync()).Id);
        }
    }

    [Fact]
    public async Task Import_FutureDataVersion_IsRejectedBeforeTouchingExistingData()
    {
        await using var environment = await BackupEnvironment.CreateAsync();
        var backupPath = Path.Combine(environment.Root, "future.dioritebackup");
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("backup.json");
            await using var writer = new StreamWriter(entry.Open());
            await writer.WriteAsync(
                $$"""{"formatVersion":{{AppDataVersion.BackupFormatVersion}},"dataVersion":{{AppDataVersion.Current + 1}},"includesLogs":false,"playlists":[]}""");
        }

        var result = await environment.Backups.ImportAsync(backupPath);

        Assert.False(result.IsSuccess);
        Assert.Contains("更高的数据版本", result.ErrorMessage);
        await using var db = await environment.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Playlists.ToListAsync());
    }

    [Fact]
    public async Task Import_WhenPlaylistConflicts_ReportsConflictsWithoutChangingLocalData()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "same-name.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        var localPlaylistId = Guid.NewGuid();
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Playlists.Add(new Playlist
            {
                Id = localPlaylistId,
                Name = "Alpha",
                SourceUrl = "https://www.youtube.com/playlist?list=PLLOCAL",
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.False(import.IsSuccess);
        var conflict = Assert.Single(import.PlaylistConflicts);
        Assert.Equal(seeded.FirstPlaylistId, conflict.BackupPlaylistId);
        Assert.Equal("Alpha", conflict.BackupPlaylistName);
        Assert.Equal(localPlaylistId, conflict.LocalPlaylistId);
        Assert.Equal("Alpha", conflict.LocalPlaylistName);
        Assert.False(conflict.IdMatches);
        Assert.True(conflict.NameMatches);
        Assert.Contains("同名播放列表“Alpha”", import.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var playlist = await db.Playlists.AsNoTracking().SingleAsync();
            Assert.Equal(localPlaylistId, playlist.Id);
            Assert.Empty(await db.PlaylistItems.ToListAsync());
            Assert.Empty(await db.DownloadJobs.ToListAsync());
            Assert.Empty(await db.Videos.ToListAsync());
        }
    }

    [Fact]
    public async Task Import_Overwrite_ReplacesConflictingLocalPlaylistJobsAndLogs()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "source job log");
        var backupPath = Path.Combine(source.Root, "exports", "alpha.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        var firstImport = await target.Backups.ImportAsync(backupPath);
        Assert.True(firstImport.IsSuccess, firstImport.ErrorMessage);

        var blocked = await target.Backups.ImportAsync(backupPath);
        Assert.False(blocked.IsSuccess);
        Assert.Contains("已存在 ID 相同的播放列表", blocked.ErrorMessage);
        var conflict = Assert.Single(blocked.PlaylistConflicts);
        Assert.True(conflict.IdMatches);
        Assert.True(conflict.NameMatches);

        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var local = await db.Playlists.SingleAsync(playlist => playlist.Id == seeded.FirstPlaylistId);
            local.DescriptionTemplate = "local edit";
            await db.SaveChangesAsync();
        }

        target.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "local job log");

        var overwrite = await target.Backups.ImportAsync(
            backupPath,
            new BackupImportOptions(BackupPlaylistConflictPolicy.Overwrite));

        Assert.True(overwrite.IsSuccess, overwrite.ErrorMessage);
        Assert.Equal(1, overwrite.OverwrittenPlaylistCount);
        Assert.Equal(1, overwrite.PlaylistCount);
        Assert.Equal(1, overwrite.LogFileCount);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var playlist = await db.Playlists.AsNoTracking().SingleAsync();
            Assert.Equal(seeded.FirstPlaylistId, playlist.Id);
            Assert.Equal("Alpha", playlist.Name);
            Assert.Equal("{title}", playlist.DescriptionTemplate);
            Assert.Single(await db.PlaylistItems.AsNoTracking().ToListAsync());
            Assert.Single(await db.DownloadJobs.AsNoTracking().ToListAsync());
            Assert.Single(await db.JobSteps.AsNoTracking().ToListAsync());
            Assert.Single(await db.Videos.AsNoTracking().ToListAsync());
        }

        Assert.Equal(
            "source job log",
            File.ReadAllText(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.Combine(target.Root, "logs"), "*", SearchOption.AllDirectories),
            path => path.EndsWith(".import-bak", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_Overwrite_ReplacesSameNameLocalPlaylistWithBackupCopy()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var backupPath = Path.Combine(source.Root, "exports", "alpha.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        var localPlaylistId = Guid.NewGuid();
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Playlists.Add(new Playlist
            {
                Id = localPlaylistId,
                Name = "Alpha",
                SourceUrl = "https://www.youtube.com/playlist?list=PLLOCAL",
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        var overwrite = await target.Backups.ImportAsync(
            backupPath,
            new BackupImportOptions(BackupPlaylistConflictPolicy.Overwrite));

        Assert.True(overwrite.IsSuccess, overwrite.ErrorMessage);
        Assert.Equal(1, overwrite.OverwrittenPlaylistCount);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var playlist = await db.Playlists.AsNoTracking().SingleAsync();
            Assert.Equal(seeded.FirstPlaylistId, playlist.Id);
            Assert.Equal("Alpha", playlist.Name);
            Assert.Equal("https://www.youtube.com/playlist?list=PLALPHA", playlist.SourceUrl);
            Assert.Single(await db.PlaylistItems.AsNoTracking().ToListAsync());
        }
    }

    [Fact]
    public async Task Import_Overwrite_WhenUnrelatedConflictRemains_RollsBackLocalPlaylist()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        source.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "source job log");
        var backupPath = Path.Combine(source.Root, "exports", "alpha-with-logs.dioritebackup");
        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: true));
        Assert.True(export.IsSuccess, export.ErrorMessage);

        // The local playlist named Alpha is overwritten, but another local playlist still
        // references a video with the same identity as the backup video, so the import must
        // roll back the deleted playlist and leave its log files alone.
        var localPlaylistId = Guid.NewGuid();
        var blockingPlaylistId = Guid.NewGuid();
        var blockingVideoId = Guid.NewGuid();
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            db.Playlists.AddRange(
                new Playlist
                {
                    Id = localPlaylistId,
                    Name = "Alpha",
                    SourceUrl = "https://www.youtube.com/playlist?list=PLLOCAL",
                    CreatedAtUtc = Now,
                    UpdatedAtUtc = Now
                },
                new Playlist
                {
                    Id = blockingPlaylistId,
                    Name = "Gamma",
                    SourceUrl = "https://www.youtube.com/playlist?list=PLGAMMA",
                    CreatedAtUtc = Now,
                    UpdatedAtUtc = Now
                });
            db.Videos.Add(new Video
            {
                Id = blockingVideoId,
                ExternalId = "backup-video",
                Title = "Shared video",
                Url = "https://www.youtube.com/watch?v=backup-video"
            });
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = blockingPlaylistId,
                VideoId = blockingVideoId,
                Code = "01",
                Position = 1,
                AddedAtUtc = Now
            });
            await db.SaveChangesAsync();
        }

        target.WriteLog(Path.Combine("jobs", $"{seeded.JobId:N}.log"), "local orphan job log");

        var overwrite = await target.Backups.ImportAsync(
            backupPath,
            new BackupImportOptions(BackupPlaylistConflictPolicy.Overwrite));

        Assert.False(overwrite.IsSuccess);
        Assert.Contains("已存在相同的视频", overwrite.ErrorMessage);
        await using (var db = await target.Factory.CreateDbContextAsync())
        {
            var playlist = await db.Playlists.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == localPlaylistId);
            Assert.Equal("Alpha", playlist.Name);
            Assert.Equal(2, await db.Playlists.CountAsync());
            Assert.Empty(await db.DownloadJobs.ToListAsync());
            Assert.Empty(await db.JobSteps.ToListAsync());
        }

        Assert.Equal(
            "local orphan job log",
            File.ReadAllText(target.LogPath(Path.Combine("jobs", $"{seeded.JobId:N}.log"))));
    }

    [Fact]
    public async Task ExportImport_IncludesReplacementRules_MergesNewAndSkipsExistingSources()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var sourceSettings = await source.Settings.LoadAsync();
        await source.Settings.SaveAsync(sourceSettings with
        {
            TextReplacementRules =
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("他妈的", string.Empty),
                new TextReplacementRule("动物之井", "动物井")
            ]
        });
        var targetSettings = await target.Settings.LoadAsync();
        await target.Settings.SaveAsync(targetSettings with
        {
            YtDlpPath = "C:\\Tools\\yt-dlp.exe",
            Theme = AppThemePreference.Dark,
            TextReplacementRules =
            [
                new TextReplacementRule("奥利弗", "本地值"),
                new TextReplacementRule("已有词条", "保留")
            ]
        });
        var backupPath = Path.Combine(source.Root, "exports", "rules.dioritebackup");

        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection(
                [seeded.FirstPlaylistId],
                IncludeLogs: false,
                IncludeTextReplacementRules: true));

        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(3, export.TextReplacementRuleCount);

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        Assert.Equal(2, import.TextReplacementRuleCount);
        Assert.Equal(1, import.SkippedTextReplacementRuleCount);
        var mergedSettings = await target.Settings.LoadAsync();
        Assert.Equal("C:\\Tools\\yt-dlp.exe", mergedSettings.YtDlpPath);
        Assert.Equal(AppThemePreference.Dark, mergedSettings.Theme);
        Assert.Equal(
            [
                new TextReplacementRule("奥利弗", "本地值"),
                new TextReplacementRule("已有词条", "保留"),
                new TextReplacementRule("他妈的", string.Empty),
                new TextReplacementRule("动物之井", "动物井")
            ],
            mergedSettings.TextReplacementRules);
    }

    [Fact]
    public async Task Export_WithoutReplacementRules_LeavesLocalRulesUntouchedOnImport()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var sourceSettings = await source.Settings.LoadAsync();
        await source.Settings.SaveAsync(sourceSettings with
        {
            TextReplacementRules = [new TextReplacementRule("奥利弗", "Oliver")]
        });
        var targetSettings = await target.Settings.LoadAsync();
        await target.Settings.SaveAsync(targetSettings with
        {
            TextReplacementRules = [new TextReplacementRule("本地词条", "保留")]
        });
        var backupPath = Path.Combine(source.Root, "exports", "no-rules.dioritebackup");

        var export = await source.Backups.ExportAsync(
            backupPath,
            new BackupSelection(
                [seeded.FirstPlaylistId],
                IncludeLogs: false,
                IncludeTextReplacementRules: false));

        Assert.True(export.IsSuccess, export.ErrorMessage);
        Assert.Equal(0, export.TextReplacementRuleCount);
        using (var archive = ZipFile.OpenRead(backupPath))
        {
            var entry = Assert.Single(archive.Entries, candidate => candidate.FullName == "backup.json");
            using var reader = new StreamReader(entry.Open());
            using var manifest = JsonDocument.Parse(await reader.ReadToEndAsync());
            Assert.False(manifest.RootElement.GetProperty("includesTextReplacementRules").GetBoolean());
            Assert.Equal(0, manifest.RootElement.GetProperty("textReplacementRules").GetArrayLength());
        }

        var import = await target.Backups.ImportAsync(backupPath);

        Assert.True(import.IsSuccess, import.ErrorMessage);
        Assert.Equal(0, import.TextReplacementRuleCount);
        Assert.Equal(0, import.SkippedTextReplacementRuleCount);
        var loadedSettings = await target.Settings.LoadAsync();
        Assert.Equal(
            [new TextReplacementRule("本地词条", "保留")],
            loadedSettings.TextReplacementRules);
    }

    [Fact]
    public async Task Import_RulesInManifestWithFlagDisabled_IsRejectedBeforeChangingSettings()
    {
        await using var source = await BackupEnvironment.CreateAsync();
        await using var target = await BackupEnvironment.CreateAsync();
        var seeded = await source.SeedAsync();
        var sourceSettings = await source.Settings.LoadAsync();
        await source.Settings.SaveAsync(sourceSettings with
        {
            TextReplacementRules = [new TextReplacementRule("奥利弗", "Oliver")]
        });
        var exportPath = Path.Combine(source.Root, "exports", "rules-flag.dioritebackup");
        var export = await source.Backups.ExportAsync(
            exportPath,
            new BackupSelection([seeded.FirstPlaylistId], IncludeLogs: false));
        Assert.True(export.IsSuccess, export.ErrorMessage);
        var invalidPath = Path.Combine(source.Root, "exports", "invalid-rules-flag.dioritebackup");
        string manifestJson;
        using (var archive = ZipFile.OpenRead(exportPath))
        {
            var entry = Assert.Single(archive.Entries, candidate => candidate.FullName == "backup.json");
            using var reader = new StreamReader(entry.Open());
            manifestJson = await reader.ReadToEndAsync();
        }

        var patchedManifest = manifestJson.Replace(
            "\"includesTextReplacementRules\": true",
            "\"includesTextReplacementRules\": false",
            StringComparison.Ordinal);
        Assert.NotEqual(manifestJson, patchedManifest);
        using (var sourceArchive = ZipFile.OpenRead(exportPath))
        using (var targetArchive = ZipFile.Open(invalidPath, ZipArchiveMode.Create))
        {
            foreach (var entry in sourceArchive.Entries.Where(candidate => candidate.FullName != "backup.json"))
            {
                var copy = targetArchive.CreateEntry(entry.FullName);
                await using var input = entry.Open();
                await using var output = copy.Open();
                await input.CopyToAsync(output);
            }

            var manifestEntry = targetArchive.CreateEntry("backup.json");
            await using var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false));
            await writer.WriteAsync(patchedManifest);
        }

        var targetSettings = await target.Settings.LoadAsync();
        await target.Settings.SaveAsync(targetSettings with
        {
            TextReplacementRules = [new TextReplacementRule("本地词条", "保留")]
        });

        var import = await target.Backups.ImportAsync(invalidPath);

        Assert.False(import.IsSuccess);
        Assert.Contains("未启用替换词表", import.ErrorMessage);
        var settingsAfterImport = await target.Settings.LoadAsync();
        Assert.Equal(
            [new TextReplacementRule("本地词条", "保留")],
            settingsAfterImport.TextReplacementRules);
        await using var db = await target.Factory.CreateDbContextAsync();
        Assert.Empty(await db.Playlists.ToListAsync());
    }

    private sealed class BackupEnvironment : IAsyncDisposable
    {
        private BackupEnvironment(string root, ServiceProvider provider)
        {
            Root = root;
            Provider = provider;
        }

        public string Root { get; }
        public ServiceProvider Provider { get; }
        public IAppBackupService Backups => Provider.GetRequiredService<IAppBackupService>();
        public IAppSettingsService Settings => Provider.GetRequiredService<IAppSettingsService>();
        public IDbContextFactory<DioriteDbContext> Factory =>
            Provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();

        public static async Task<BackupEnvironment> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"diorite-backup-tests-{Guid.NewGuid():N}");
            var services = new ServiceCollection();
            services.AddDioriteInfrastructure(options =>
                options.DatabasePath = Path.Combine(root, "database", "diorite-manager.db"));
            var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            return new BackupEnvironment(root, provider);
        }

        public async Task<SeededBackup> SeedAsync()
        {
            var firstPlaylistId = Guid.NewGuid();
            var secondPlaylistId = Guid.NewGuid();
            var videoId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var jobId = Guid.NewGuid();
            var thumbnailPath = ThumbnailPath(firstPlaylistId);
            Directory.CreateDirectory(Path.GetDirectoryName(thumbnailPath)!);
            await File.WriteAllBytesAsync(thumbnailPath, SeededThumbnailBytes);
            await using var db = await Factory.CreateDbContextAsync();
            db.Playlists.AddRange(
                new Playlist
                {
                    Id = firstPlaylistId,
                    Name = "Alpha",
                    SourceUrl = "https://www.youtube.com/playlist?list=PLALPHA",
                    DescriptionTemplate = "{title}",
                    ThumbnailPath = thumbnailPath,
                    CreatedAtUtc = Now.AddDays(-2),
                    UpdatedAtUtc = Now.AddDays(-1),
                    LastSyncedAtUtc = Now.AddHours(-2)
                },
                new Playlist
                {
                    Id = secondPlaylistId,
                    Name = "Beta",
                    SourceUrl = "https://www.youtube.com/playlist?list=PLBETA",
                    CreatedAtUtc = Now.AddDays(-1),
                    UpdatedAtUtc = Now
                });
            db.Videos.Add(new Video
            {
                Id = videoId,
                ExternalId = "backup-video",
                Title = "Backup video",
                Url = "https://www.youtube.com/watch?v=backup-video",
                Description = "Full description",
                PublishedDate = new DateOnly(2025, 1, 2),
                DetailsUpdatedAtUtc = Now.AddMinutes(-5),
                MetadataUpdatedAtUtc = Now.AddMinutes(-10)
            });
            db.VideoChapters.Add(new VideoChapter
            {
                Id = Guid.NewGuid(),
                VideoId = videoId,
                Position = 0,
                Title = "Opening",
                StartTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(10)
            });
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = itemId,
                PlaylistId = firstPlaylistId,
                VideoId = videoId,
                Code = "01",
                Position = 1,
                Status = PlaylistItemStatus.Completed,
                AddedAtUtc = Now.AddHours(-2)
            });
            db.DownloadJobs.Add(new DownloadJob
            {
                Id = jobId,
                PlaylistId = firstPlaylistId,
                PlaylistItemId = itemId,
                VideoId = videoId,
                Status = DownloadJobStatus.Completed,
                AttemptNumber = 2,
                ExitCode = 0,
                CreatedAtUtc = Now.AddHours(-1),
                StartedAtUtc = Now.AddMinutes(-50),
                FinishedAtUtc = Now.AddMinutes(-40),
                LogPath = "old-path"
            });
            db.JobSteps.Add(new JobStep
            {
                Id = Guid.NewGuid(),
                JobId = jobId,
                StepType = JobStepType.Download,
                Sequence = 0,
                Status = JobStepStatus.Succeeded,
                ToolName = "yt-dlp",
                ExitCode = 0,
                StartedAtUtc = Now.AddMinutes(-50),
                FinishedAtUtc = Now.AddMinutes(-40)
            });
            await db.SaveChangesAsync();
            return new SeededBackup(firstPlaylistId, secondPlaylistId, videoId, itemId, jobId);
        }

        public void WriteLog(string relativePath, string content)
        {
            var path = LogPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public string LogPath(string relativePath) => Path.Combine(Root, "logs", relativePath);

        public string ThumbnailPath(Guid playlistId) =>
            Path.Combine(Root, "cache", "thumbnails", $"{playlistId:N}.jpg");

        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed record SeededBackup(
        Guid FirstPlaylistId,
        Guid SecondPlaylistId,
        Guid VideoId,
        Guid ItemId,
        Guid JobId);
}
