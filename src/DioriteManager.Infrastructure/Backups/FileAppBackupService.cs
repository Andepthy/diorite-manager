using System.IO.Compression;
using System.Text.Json;
using DioriteManager.Application.Backups;
using DioriteManager.Application.Data;
using DioriteManager.Application.Settings;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Backups;

/// <summary>
/// Exports selected playlists together with the task logs of their jobs into one
/// compressed file. Imports preflight every conflict and either commit the complete
/// backup or leave existing data and logs untouched.
/// </summary>
public sealed class FileAppBackupService(
    IDbContextFactory<DioriteDbContext> contextFactory,
    DatabaseOptions options,
    IAppSettingsService settingsService,
    TimeProvider? timeProvider = null) : IAppBackupService
{
    private const string ManifestEntryName = "backup.json";
    private const string LogsEntryPrefix = "logs/";
    private const string ThumbnailsEntryPrefix = "thumbnails/";
    private static readonly HashSet<string> AllowedThumbnailExtensions =
        new([".jpg", ".jpeg", ".png", ".webp", ".gif"], StringComparer.OrdinalIgnoreCase);
    private readonly string _logsDirectory = Path.Combine(ResolveAppDataDirectory(options.DatabasePath), "logs");
    private readonly string _thumbnailDirectory = Path.Combine(
        ResolveAppDataDirectory(options.DatabasePath),
        "cache",
        "thumbnails");
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<BackupOperationResult> ExportAsync(
        string filePath,
        BackupSelection selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(selection);
        var playlistIds = selection.PlaylistIds.Distinct().ToList();
        if (playlistIds.Count == 0)
        {
            // Task logs belong to jobs, and jobs belong to playlists: there is nothing to
            // back up without at least one selected playlist.
            return new BackupOperationResult(false, "请至少选择一个播放列表。");
        }

        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return new BackupOperationResult(false, "备份文件路径无效。");
        }

        var temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var playlists = await dbContext.Playlists
                .AsNoTracking()
                .Where(playlist => playlistIds.Contains(playlist.Id))
                .Include(playlist => playlist.Items.OrderBy(item => item.Position))
                    .ThenInclude(item => item.Video)
                        .ThenInclude(video => video!.Chapters)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (playlists.Count != playlistIds.Count)
            {
                return new BackupOperationResult(false, "部分所选播放列表已不存在，请刷新后重试。");
            }

            var jobs = await dbContext.DownloadJobs
                .AsNoTracking()
                .Where(job => playlistIds.Contains(job.PlaylistId) &&
                              (job.Status == DownloadJobStatus.Completed ||
                               job.Status == DownloadJobStatus.Failed ||
                               job.Status == DownloadJobStatus.Cancelled ||
                               job.Status == DownloadJobStatus.Interrupted))
                .OrderBy(job => job.CreatedAtUtc)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var jobIds = jobs.Select(job => job.Id).ToList();
            var steps = await dbContext.JobSteps
                .AsNoTracking()
                .Where(step => jobIds.Contains(step.JobId))
                .OrderBy(step => step.JobId)
                .ThenBy(step => step.Sequence)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var logFiles = selection.IncludeLogs
                ? CollectJobLogs(jobIds)
                : [];
            var thumbnailFiles = new List<ThumbnailFile>();
            var thumbnailEntriesByPlaylistId = new Dictionary<Guid, string>();
            foreach (var playlist in playlists)
            {
                var thumbnailPath = ResolveThumbnailSource(playlist);
                if (thumbnailPath is null)
                {
                    continue;
                }

                var entryName = ThumbnailsEntryPrefix + playlist.Id.ToString("N") +
                    Path.GetExtension(thumbnailPath).ToLowerInvariant();
                thumbnailEntriesByPlaylistId[playlist.Id] = entryName;
                thumbnailFiles.Add(new ThumbnailFile(thumbnailPath, entryName));
            }

            TextReplacementRule[] exportedRules = [];
            if (selection.IncludeTextReplacementRules)
            {
                var settings = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
                exportedRules = TextReplacementRuleValidation.NormalizeAll(settings.TextReplacementRules);
                if (TextReplacementRuleValidation.ValidateRuleSet(exportedRules) is { } rulesError)
                {
                    return new BackupOperationResult(false, $"当前替换词表无效，无法导出：{rulesError}");
                }
            }

            var manifest = new BackupManifest
            {
                FormatVersion = AppDataVersion.BackupFormatVersion,
                DataVersion = AppDataVersion.Current,
                CreatedAtUtc = _timeProvider.GetUtcNow(),
                IncludesLogs = selection.IncludeLogs,
                IncludesTextReplacementRules = selection.IncludeTextReplacementRules,
                TextReplacementRules = exportedRules.ToList(),
                Playlists = playlists.OrderBy(playlist => playlist.CreatedAtUtc).Select(playlist =>
                    MapPlaylist(
                        playlist,
                        jobs.Where(job => job.PlaylistId == playlist.Id).ToList(),
                        steps.GroupBy(step => step.JobId).ToDictionary(group => group.Key, group => group.ToList()),
                        thumbnailEntriesByPlaylistId.GetValueOrDefault(playlist.Id),
                        selection.IncludeLogs))
                    .ToList()
            };

            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 81920,
                             useAsync: true))
            await using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                await using (var manifestStream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(
                        manifestStream,
                        manifest,
                        BackupJsonContext.Default.BackupManifest,
                        cancellationToken).ConfigureAwait(false);
                }

                foreach (var thumbnailFile in thumbnailFiles)
                {
                    await AddFileEntryAsync(
                        archive,
                        thumbnailFile.EntryName,
                        thumbnailFile.FullPath,
                        cancellationToken).ConfigureAwait(false);
                }

                foreach (var logFile in logFiles)
                {
                    await AddFileEntryAsync(
                        archive,
                        LogsEntryPrefix + logFile.RelativePath.Replace('\\', '/'),
                        logFile.FullPath,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
            return new BackupOperationResult(true, null, manifest.Playlists.Count, logFiles.Count)
            {
                TextReplacementRuleCount = exportedRules.Length
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new BackupOperationResult(false, $"导出备份失败：{exception.Message}");
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    public Task<BackupOperationResult> ImportAsync(
        string filePath,
        CancellationToken cancellationToken = default) =>
        ImportAsync(filePath, new BackupImportOptions(), cancellationToken);

    public async Task<BackupOperationResult> ImportAsync(
        string filePath,
        BackupImportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(options);
        var stagingDirectory = Path.Combine(
            Path.GetTempPath(),
            "DioriteManagerBackup",
            Guid.NewGuid().ToString("N"));
        try
        {
            if (!File.Exists(filePath))
            {
                return new BackupOperationResult(false, "找不到要导入的备份文件。");
            }

            BackupManifest manifest;
            List<StagedLog> stagedLogs;
            List<StagedThumbnail> stagedThumbnails;
            await using (var stream = new FileStream(
                             filePath,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             bufferSize: 81920,
                             useAsync: true))
            await using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var manifestEntry = archive.Entries.FirstOrDefault(entry =>
                    string.Equals(entry.FullName, ManifestEntryName, StringComparison.Ordinal));
                if (manifestEntry is null)
                {
                    return new BackupOperationResult(false, "备份文件缺少 backup.json。");
                }

                await using (var manifestStream = manifestEntry.Open())
                {
                    manifest = await JsonSerializer.DeserializeAsync(
                        manifestStream,
                        BackupJsonContext.Default.BackupManifest,
                        cancellationToken).ConfigureAwait(false)
                        ?? throw new InvalidDataException("备份清单为空或格式无效。");
                }

                if (manifest.FormatVersion != AppDataVersion.BackupFormatVersion)
                {
                    return new BackupOperationResult(
                        false,
                        $"不支持的备份文件格式版本 {manifest.FormatVersion}。");
                }

                if (manifest.DataVersion > AppDataVersion.Current)
                {
                    return new BackupOperationResult(
                        false,
                        $"备份来自更高的数据版本 {manifest.DataVersion}，当前应用只支持到版本 {AppDataVersion.Current}。");
                }

                if (manifest.DataVersion < AppDataVersion.Current)
                {
                    return new BackupOperationResult(
                        false,
                        $"备份数据版本 {manifest.DataVersion} 过旧，没有可用的升级步骤。");
                }

                manifest.Playlists ??= [];
                manifest.TextReplacementRules ??= [];
                foreach (var playlist in manifest.Playlists)
                {
                    playlist.Items ??= [];
                    playlist.Jobs ??= [];
                    foreach (var item in playlist.Items)
                    {
                        item.Video ??= new BackupVideo();
                        item.Video.Chapters ??= [];
                    }

                    foreach (var job in playlist.Jobs)
                    {
                        job.Steps ??= [];
                    }
                }

                var manifestConflict = ValidateManifest(manifest);
                if (manifestConflict is not null)
                {
                    return new BackupOperationResult(false, $"无法导入备份：{manifestConflict}");
                }

                // Only the task logs of the jobs listed in the manifest are restored. Older
                // backups may still contain unrelated log files bundled from the whole logs
                // directory; those entries are validated but ignored so they can neither
                // block the import nor write files for jobs that are not being imported.
                var expectedLogEntries = manifest.Playlists
                    .SelectMany(playlist => playlist.Jobs)
                    .Select(job => LogsEntryPrefix + "jobs/" + job.Job.Id.ToString("N") + ".log")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var thumbnailOwners = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
                foreach (var playlist in manifest.Playlists)
                {
                    if (string.IsNullOrWhiteSpace(playlist.ThumbnailFile))
                    {
                        playlist.ThumbnailFile = null;
                        continue;
                    }

                    if (!TryGetThumbnailExtension(playlist.ThumbnailFile, playlist.Id, out var extension) ||
                        !string.Equals(
                            playlist.ThumbnailFile,
                            ThumbnailsEntryPrefix + playlist.Id.ToString("N") + extension,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return new BackupOperationResult(
                            false,
                            $"备份包含无效的播放列表缩略图路径：{playlist.ThumbnailFile}");
                    }

                    if (!thumbnailOwners.TryAdd(playlist.ThumbnailFile, playlist.Id))
                    {
                        return new BackupOperationResult(
                            false,
                            $"备份包含重复的播放列表缩略图路径：{playlist.ThumbnailFile}");
                    }
                }

                var logEntries = new List<ZipArchiveEntry>();
                var logNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var thumbnailEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in archive.Entries)
                {
                    if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (entry.FullName.StartsWith(ThumbnailsEntryPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (entry.FullName.EndsWith('/') ||
                            !thumbnailOwners.ContainsKey(entry.FullName) ||
                            !thumbnailEntries.TryAdd(entry.FullName, entry))
                        {
                            return new BackupOperationResult(
                                false,
                                $"备份包含无效或重复的缩略图条目：{entry.FullName}");
                        }

                        continue;
                    }

                    if (!entry.FullName.StartsWith(LogsEntryPrefix, StringComparison.Ordinal))
                    {
                        return new BackupOperationResult(false, $"备份包含未知条目：{entry.FullName}");
                    }

                    if (!manifest.IncludesLogs)
                    {
                        return new BackupOperationResult(false, "备份清单未启用日志，但文件中包含日志条目。");
                    }

                    if (!TryResolveLogTarget(entry.FullName, out _) ||
                        !logNames.Add(entry.FullName))
                    {
                        return new BackupOperationResult(false, $"备份包含无效或重复的日志路径：{entry.FullName}");
                    }

                    if (entry.FullName.EndsWith('/'))
                    {
                        continue;
                    }

                    if (!expectedLogEntries.Contains(entry.FullName))
                    {
                        continue;
                    }

                    logEntries.Add(entry);
                }

                stagedLogs = [];
                foreach (var entry in logEntries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TryResolveLogTarget(entry.FullName, out var targetPath);
                    var stagedPath = Path.Combine(stagingDirectory, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    EnsureChildPath(stagingDirectory, stagedPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                    await CopyArchiveEntryAsync(entry, stagedPath, cancellationToken).ConfigureAwait(false);
                    stagedLogs.Add(new StagedLog(stagedPath, targetPath));
                }

                stagedThumbnails = [];
                foreach (var (entryName, playlistId) in thumbnailOwners)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!thumbnailEntries.TryGetValue(entryName, out var entry))
                    {
                        return new BackupOperationResult(
                            false,
                            $"备份缺少播放列表缩略图文件：{entryName}");
                    }

                    TryGetThumbnailExtension(entryName, playlistId, out var extension);
                    var targetPath = Path.Combine(_thumbnailDirectory, $"{playlistId:N}{extension}");
                    if (!EnsureChildPath(_thumbnailDirectory, targetPath))
                    {
                        return new BackupOperationResult(false, $"缩略图目标路径无效：{entryName}");
                    }

                    var stagedPath = Path.Combine(
                        stagingDirectory,
                        entryName.Replace('/', Path.DirectorySeparatorChar));
                    EnsureChildPath(stagingDirectory, stagedPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                    await CopyArchiveEntryAsync(entry, stagedPath, cancellationToken).ConfigureAwait(false);
                    stagedThumbnails.Add(new StagedThumbnail(playlistId, stagedPath, targetPath));
                }
            }

            AppSettings? originalSettings = null;
            AppSettings? updatedSettings = null;
            var addedRuleCount = 0;
            var skippedRuleCount = 0;
            if (manifest.TextReplacementRules.Count > 0)
            {
                originalSettings = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
                var mergedRules = MergeTextReplacementRules(
                    originalSettings.TextReplacementRules,
                    manifest.TextReplacementRules,
                    out addedRuleCount,
                    out skippedRuleCount);
                if (addedRuleCount > 0)
                {
                    if (TextReplacementRuleValidation.ValidateRuleSet(mergedRules) is { } mergedRuleError)
                    {
                        return new BackupOperationResult(
                            false,
                            $"导入已取消，未修改任何内容：合并后的替换词表无效：{mergedRuleError}");
                    }

                    updatedSettings = originalSettings with { TextReplacementRules = mergedRules };
                }
            }

            await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await dbContext.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            var playlistConflicts = await FindPlaylistConflictsAsync(dbContext, manifest, cancellationToken)
                .ConfigureAwait(false);
            var overwrittenPlaylistCount = 0;
            if (playlistConflicts.Count > 0)
            {
                if (options.PlaylistConflictPolicy != BackupPlaylistConflictPolicy.Overwrite)
                {
                    return new BackupOperationResult(
                        false,
                        $"导入已取消，未修改任何内容：{FormatPlaylistConflictMessage(playlistConflicts)}")
                    {
                        PlaylistConflicts = playlistConflicts
                    };
                }

                var overwriteLocalIds = playlistConflicts.Select(conflict => conflict.LocalPlaylistId).ToHashSet();
                await dbContext.Playlists
                    .Where(playlist => overwriteLocalIds.Contains(playlist.Id))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
                overwrittenPlaylistCount = overwriteLocalIds.Count;
            }

            var conflict = await FindConflictAsync(
                    dbContext,
                    manifest,
                    cancellationToken)
                .ConfigureAwait(false);
            if (conflict is not null)
            {
                return new BackupOperationResult(false, $"导入已取消，未修改任何内容：{conflict}");
            }

            var movedLogs = new List<string>();
            var replacedLogBackups = new List<(string TargetPath, string BackupPath)>();
            var movedThumbnails = new List<string>();
            var settingsSaved = false;
            var thumbnailTargets = stagedThumbnails.ToDictionary(
                thumbnail => thumbnail.PlaylistId,
                thumbnail => thumbnail.TargetPath);
            try
            {
                AddImportedData(dbContext, manifest, thumbnailTargets);
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                foreach (var log in stagedLogs)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(log.TargetPath)!);
                    if (File.Exists(log.TargetPath))
                    {
                        // Keep the replaced log until the transaction commits so a later
                        // failure can put the original file back.
                        var backupPath = $"{log.TargetPath}.{Guid.NewGuid():N}.import-bak";
                        File.Move(log.TargetPath, backupPath);
                        replacedLogBackups.Add((log.TargetPath, backupPath));
                    }

                    File.Move(log.StagedPath, log.TargetPath);
                    movedLogs.Add(log.TargetPath);
                }

                foreach (var thumbnail in stagedThumbnails)
                {
                    Directory.CreateDirectory(_thumbnailDirectory);
                    File.Move(thumbnail.StagedPath, thumbnail.TargetPath, overwrite: true);
                    movedThumbnails.Add(thumbnail.TargetPath);
                }

                if (updatedSettings is not null)
                {
                    // Write the merged rules before committing the database transaction; if
                    // the commit fails the catch block restores the previous settings file.
                    await settingsService.SaveAsync(updatedSettings, cancellationToken).ConfigureAwait(false);
                    settingsSaved = true;
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                foreach (var (_, backupPath) in replacedLogBackups)
                {
                    TryDeleteFile(backupPath);
                }
            }
            catch
            {
                foreach (var movedLog in movedLogs)
                {
                    TryDeleteFile(movedLog);
                }

                foreach (var (targetPath, backupPath) in replacedLogBackups)
                {
                    TryRestoreFile(backupPath, targetPath);
                }

                foreach (var movedThumbnail in movedThumbnails)
                {
                    TryDeleteFile(movedThumbnail);
                }

                if (settingsSaved && originalSettings is not null)
                {
                    try
                    {
                        await settingsService.SaveAsync(originalSettings, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception restoreException)
                    {
                        System.Diagnostics.Debug.WriteLine($"Unable to restore settings after failed backup import: {restoreException}");
                    }
                }

                throw;
            }

            return new BackupOperationResult(
                true,
                null,
                manifest.Playlists.Count,
                stagedLogs.Count)
            {
                OverwrittenPlaylistCount = overwrittenPlaylistCount,
                TextReplacementRuleCount = addedRuleCount,
                SkippedTextReplacementRuleCount = skippedRuleCount
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new BackupOperationResult(false, $"导入备份失败：{exception.Message}");
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private List<LogFile> CollectJobLogs(IReadOnlyList<Guid> jobIds)
    {
        var logFiles = new List<LogFile>();
        foreach (var jobId in jobIds)
        {
            var path = GetJobLogPath(jobId);
            if (!File.Exists(path))
            {
                continue;
            }

            logFiles.Add(new LogFile(path, Path.Combine("jobs", jobId.ToString("N") + ".log")));
        }

        return logFiles
            .OrderBy(log => log.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static BackupPlaylist MapPlaylist(
        Playlist playlist,
        IReadOnlyList<DownloadJob> jobs,
        IReadOnlyDictionary<Guid, List<JobStep>> stepsByJob,
        string? thumbnailFile,
        bool includeLogs) => new()
    {
        Id = playlist.Id,
        Name = playlist.Name,
        SourceUrl = playlist.SourceUrl,
        WorkingDirectory = playlist.WorkingDirectory,
        SubtitleDirectory = playlist.SubtitleDirectory,
        DescriptionTemplate = playlist.DescriptionTemplate,
        TranslationPromptTemplate = playlist.TranslationPromptTemplate,
        ThumbnailFile = thumbnailFile,
        CreatedAtUtc = playlist.CreatedAtUtc,
        UpdatedAtUtc = playlist.UpdatedAtUtc,
        LastSyncedAtUtc = playlist.LastSyncedAtUtc,
        Items = playlist.Items.OrderBy(item => item.Position).Select(item => new BackupPlaylistItem
        {
            Id = item.Id,
            Code = item.Code,
            IsCodeCustom = item.IsCodeCustom,
            CustomPlaceholder = item.CustomPlaceholder,
            Position = item.Position,
            Status = item.Status,
            DownloadProgressPercent = item.DownloadProgressPercent,
            VideoProgressPercent = item.VideoProgressPercent,
            AudioProgressPercent = item.AudioProgressPercent,
            EtaText = item.EtaText,
            AddedAtUtc = item.AddedAtUtc,
            Video = MapVideo(item.Video ?? throw new InvalidDataException("播放列表条目缺少视频记录。"))
        }).ToList(),
        Jobs = jobs.Select(job =>
        {
            if (!includeLogs)
            {
                // Task history stays in the backup, but a manifest without logs must not
                // reference log files that are not part of the archive.
                job.LogPath = null;
            }

            return new BackupJob
            {
                Job = job,
                Steps = stepsByJob.GetValueOrDefault(job.Id) ?? []
            };
        }).ToList()
    };

    private static BackupVideo MapVideo(Video video) => new()
    {
        Id = video.Id,
        Platform = video.Platform,
        ExternalId = video.ExternalId,
        Title = video.Title,
        Duration = video.Duration,
        Url = video.Url,
        ThumbnailUrl = video.ThumbnailUrl,
        Description = video.Description,
        PublishedDate = video.PublishedDate,
        DetailsUpdatedAtUtc = video.DetailsUpdatedAtUtc,
        MetadataUpdatedAtUtc = video.MetadataUpdatedAtUtc,
        Chapters = video.Chapters.OrderBy(chapter => chapter.Position).ToList()
    };

    private static string? ValidateManifest(BackupManifest manifest)
    {
        if (manifest.Playlists.Count == 0)
        {
            return "备份中没有播放列表。";
        }

        if (!manifest.IncludesTextReplacementRules && manifest.TextReplacementRules.Count > 0)
        {
            return "备份清单未启用替换词表，但包含替换词条。";
        }

        foreach (var rawRule in manifest.TextReplacementRules)
        {
            if (rawRule is null)
            {
                return "备份包含空的替换词条。";
            }

            var errors = TextReplacementRuleValidation.Validate(TextReplacementRuleValidation.Normalize(rawRule));
            if (errors.Count > 0)
            {
                return $"备份包含无效的替换词条：{errors.Values.First()}";
            }
        }

        var playlistIds = new HashSet<Guid>();
        var playlistNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var videos = new Dictionary<Guid, BackupVideo>();
        var videoIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var itemIds = new HashSet<Guid>();
        var jobIds = new HashSet<Guid>();
        var stepIds = new HashSet<Guid>();
        foreach (var playlist in manifest.Playlists)
        {
            if (playlist.Id == Guid.Empty || !playlistIds.Add(playlist.Id))
            {
                return "播放列表 ID 为空或重复。";
            }

            if (PlaylistValidation.ValidateName(playlist.Name) is { } nameError)
            {
                return nameError;
            }

            if (!playlistNames.Add(playlist.Name.Trim()))
            {
                return $"备份中存在重复的播放列表名称“{playlist.Name.Trim()}”。";
            }

            var itemIdsInPlaylist = new HashSet<Guid>();
            foreach (var item in playlist.Items)
            {
                if (item.Id == Guid.Empty || !itemIds.Add(item.Id) || !itemIdsInPlaylist.Add(item.Id))
                {
                    return $"播放列表“{playlist.Name}”中存在为空或重复的视频条目 ID。";
                }

                var video = item.Video;
                if (video.Id == Guid.Empty)
                {
                    return $"播放列表“{playlist.Name}”中存在为空或重复的视频 ID。";
                }

                if (videos.TryGetValue(video.Id, out var existingVideo))
                {
                    if (!string.Equals(existingVideo.Platform, video.Platform, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(existingVideo.ExternalId, video.ExternalId, StringComparison.Ordinal))
                    {
                        return $"视频 ID {video.Id} 在备份中对应了不同的视频。";
                    }

                    continue;
                }

                var identity = $"{video.Platform}\u001F{video.ExternalId}";
                if (string.IsNullOrWhiteSpace(video.ExternalId) || !videoIdentities.Add(identity))
                {
                    return $"播放列表“{playlist.Name}”中存在无效或重复的视频标识。";
                }

                videos.Add(video.Id, video);
                var chapterIds = new HashSet<Guid>();
                foreach (var chapter in video.Chapters)
                {
                    if (chapter.Id == Guid.Empty || !chapterIds.Add(chapter.Id))
                    {
                        return $"视频“{video.Title}”中存在为空或重复的章节 ID。";
                    }
                }
            }

            var jobsInPlaylist = new HashSet<Guid>();
            foreach (var backupJob in playlist.Jobs)
            {
                var job = backupJob.Job;
                if (job.Id == Guid.Empty || !jobIds.Add(job.Id) || !jobsInPlaylist.Add(job.Id))
                {
                    return $"播放列表“{playlist.Name}”中存在为空或重复的任务 ID。";
                }

                if (!IsTerminal(job.Status))
                {
                    return $"播放列表“{playlist.Name}”包含未结束的任务，无法导入。";
                }

                if (job.PlaylistId != playlist.Id ||
                    !itemIdsInPlaylist.Contains(job.PlaylistItemId) ||
                    playlist.Items.First(item => item.Id == job.PlaylistItemId).Video.Id != job.VideoId)
                {
                    return $"播放列表“{playlist.Name}”中的任务关联无效。";
                }

                foreach (var step in backupJob.Steps)
                {
                    if (step.Id == Guid.Empty || !stepIds.Add(step.Id) || step.JobId != job.Id)
                    {
                        return $"任务 {job.Id} 中存在为空、重复或关联错误的步骤 ID。";
                    }
                }
            }
        }

        return null;
    }

    private static TextReplacementRule[] MergeTextReplacementRules(
        IReadOnlyList<TextReplacementRule>? localRules,
        IReadOnlyList<TextReplacementRule> importedRules,
        out int addedCount,
        out int skippedCount)
    {
        var merged = new List<TextReplacementRule>();
        var sources = new HashSet<string>(StringComparer.Ordinal);
        if (localRules is not null)
        {
            foreach (var rawRule in localRules)
            {
                if (rawRule is null)
                {
                    continue;
                }

                var rule = TextReplacementRuleValidation.Normalize(rawRule);
                merged.Add(rule);
                sources.Add(rule.Source);
            }
        }

        addedCount = 0;
        skippedCount = 0;
        foreach (var rawRule in importedRules)
        {
            var rule = TextReplacementRuleValidation.Normalize(rawRule);
            if (!sources.Add(rule.Source))
            {
                skippedCount++;
                continue;
            }

            merged.Add(rule);
            addedCount++;
        }

        return merged.ToArray();
    }

    private static async Task<List<BackupPlaylistConflict>> FindPlaylistConflictsAsync(
        DioriteDbContext dbContext,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        var localPlaylists = await dbContext.Playlists
            .AsNoTracking()
            .Select(playlist => new { playlist.Id, playlist.Name })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var localById = localPlaylists.ToDictionary(playlist => playlist.Id);
        var localByName = localPlaylists
            .GroupBy(playlist => playlist.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<BackupPlaylistConflict>();
        var seenLocalIds = new HashSet<Guid>();
        foreach (var backupPlaylist in manifest.Playlists)
        {
            var backupName = backupPlaylist.Name.Trim();
            var matches = new List<(Guid LocalId, string LocalName, bool IdMatches, bool NameMatches)>();
            if (localById.TryGetValue(backupPlaylist.Id, out var byId))
            {
                matches.Add((
                    byId.Id,
                    byId.Name,
                    IdMatches: true,
                    NameMatches: string.Equals(byId.Name.Trim(), backupName, StringComparison.OrdinalIgnoreCase)));
            }

            if (localByName.TryGetValue(backupName, out var byName))
            {
                foreach (var local in byName)
                {
                    if (!matches.Any(match => match.LocalId == local.Id))
                    {
                        matches.Add((local.Id, local.Name, IdMatches: local.Id == backupPlaylist.Id, NameMatches: true));
                    }
                }
            }

            foreach (var match in matches)
            {
                if (!seenLocalIds.Add(match.LocalId))
                {
                    continue;
                }

                conflicts.Add(new BackupPlaylistConflict(
                    backupPlaylist.Id,
                    backupName,
                    match.LocalId,
                    match.LocalName,
                    match.IdMatches,
                    match.NameMatches));
            }
        }

        return conflicts;
    }

    private static string FormatPlaylistConflictMessage(IReadOnlyList<BackupPlaylistConflict> conflicts) =>
        conflicts.Any(conflict => conflict.IdMatches)
            ? "已存在 ID 相同的播放列表。"
            : $"已存在同名播放列表“{conflicts[0].BackupPlaylistName}”。";

    private async Task<string?> FindConflictAsync(
        DioriteDbContext dbContext,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        var videoConflict = await ReplaceUnreferencedVideoConflictsAsync(
            dbContext,
            manifest,
            cancellationToken).ConfigureAwait(false);
        if (videoConflict is not null)
        {
            return videoConflict;
        }

        var chapterIds = manifest.Playlists.SelectMany(playlist => playlist.Items)
            .SelectMany(item => item.Video.Chapters).Select(chapter => chapter.Id).ToList();
        if (await dbContext.VideoChapters.AnyAsync(chapter => chapterIds.Contains(chapter.Id), cancellationToken)
                .ConfigureAwait(false))
        {
            return "已存在 ID 相同的视频章节。";
        }

        var itemIds = manifest.Playlists.SelectMany(playlist => playlist.Items).Select(item => item.Id).ToList();
        if (await dbContext.PlaylistItems.AnyAsync(item => itemIds.Contains(item.Id), cancellationToken)
                .ConfigureAwait(false))
        {
            return "已存在 ID 相同的播放列表视频条目。";
        }

        var jobIds = manifest.Playlists.SelectMany(playlist => playlist.Jobs).Select(job => job.Job.Id).ToList();
        if (await dbContext.DownloadJobs.AnyAsync(job => jobIds.Contains(job.Id), cancellationToken)
                .ConfigureAwait(false))
        {
            return "已存在 ID 相同的任务。";
        }

        var stepIds = manifest.Playlists.SelectMany(playlist => playlist.Jobs)
            .SelectMany(job => job.Steps).Select(step => step.Id).ToList();
        if (await dbContext.JobSteps.AnyAsync(step => stepIds.Contains(step.Id), cancellationToken)
                .ConfigureAwait(false))
        {
            return "已存在 ID 相同的任务步骤。";
        }

        // Task logs are keyed by job id and every restored job id is guaranteed not to
        // exist locally at this point (otherwise the job check above would have failed).
        // An existing file under logs/jobs/{jobId}.log can therefore only be an orphan
        // left behind by a deleted job with the same id and is safe to replace.
        return null;
    }

    private static async Task<string?> ReplaceUnreferencedVideoConflictsAsync(
        DioriteDbContext dbContext,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        var importedVideos = manifest.Playlists.SelectMany(playlist => playlist.Items)
            .Select(item => item.Video)
            .GroupBy(video => video.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var importedByIdentity = importedVideos.Values.ToDictionary(
            video => $"{video.Platform}\u001F{video.ExternalId}",
            StringComparer.OrdinalIgnoreCase);
        var videoIds = importedVideos.Keys.ToList();
        var externalIds = importedVideos.Values.Select(video => video.ExternalId).Distinct().ToList();
        var candidates = await dbContext.Videos
            .AsNoTracking()
            .Where(video => videoIds.Contains(video.Id) || externalIds.Contains(video.ExternalId))
            .Select(video => new { video.Id, video.Platform, video.ExternalId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return null;
        }

        var candidateIds = candidates.Select(video => video.Id).ToList();
        var referencedIds = await dbContext.PlaylistItems
            .Where(item => candidateIds.Contains(item.VideoId))
            .Select(item => item.VideoId)
            .Concat(dbContext.DownloadJobs
                .Where(job => candidateIds.Contains(job.VideoId))
                .Select(job => job.VideoId))
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var referenced = referencedIds.ToHashSet();
        foreach (var candidate in candidates.Where(video => referenced.Contains(video.Id)))
        {
            if (importedVideos.ContainsKey(candidate.Id))
            {
                return $"已存在 ID 相同的视频“{importedVideos[candidate.Id].Title}”。";
            }

            var identity = $"{candidate.Platform}\u001F{candidate.ExternalId}";
            if (importedByIdentity.TryGetValue(identity, out var imported))
            {
                return $"已存在相同的视频“{imported.Title}”。";
            }
        }

        // Deleting a playlist cascades its items and jobs but intentionally leaves
        // globally shared Video rows behind. Those unreferenced rows are no longer
        // user-visible content, so they must not block restoring the same video.
        var orphanIds = candidates
            .Where(video => !referenced.Contains(video.Id))
            .Where(video => importedVideos.ContainsKey(video.Id) ||
                            importedByIdentity.ContainsKey($"{video.Platform}\u001F{video.ExternalId}"))
            .Select(video => video.Id)
            .ToList();
        if (orphanIds.Count > 0)
        {
            await dbContext.Videos
                .Where(video => orphanIds.Contains(video.Id))
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return null;
    }

    private void AddImportedData(
        DioriteDbContext dbContext,
        BackupManifest manifest,
        IReadOnlyDictionary<Guid, string> thumbnailTargets)
    {
        var addedVideoIds = new HashSet<Guid>();
        foreach (var sourcePlaylist in manifest.Playlists)
        {
            dbContext.Playlists.Add(new Playlist
            {
                Id = sourcePlaylist.Id,
                Name = sourcePlaylist.Name.Trim(),
                SourceUrl = sourcePlaylist.SourceUrl,
                WorkingDirectory = sourcePlaylist.WorkingDirectory,
                SubtitleDirectory = sourcePlaylist.SubtitleDirectory,
                DescriptionTemplate = sourcePlaylist.DescriptionTemplate,
                TranslationPromptTemplate = sourcePlaylist.TranslationPromptTemplate,
                ThumbnailPath = thumbnailTargets.GetValueOrDefault(sourcePlaylist.Id),
                CreatedAtUtc = sourcePlaylist.CreatedAtUtc,
                UpdatedAtUtc = sourcePlaylist.UpdatedAtUtc,
                LastSyncedAtUtc = sourcePlaylist.LastSyncedAtUtc
            });

            foreach (var sourceItem in sourcePlaylist.Items)
            {
                var sourceVideo = sourceItem.Video;
                if (addedVideoIds.Add(sourceVideo.Id))
                {
                    dbContext.Videos.Add(new Video
                    {
                        Id = sourceVideo.Id,
                        Platform = sourceVideo.Platform,
                        ExternalId = sourceVideo.ExternalId,
                        Title = sourceVideo.Title,
                        Duration = sourceVideo.Duration,
                        Url = sourceVideo.Url,
                        ThumbnailUrl = sourceVideo.ThumbnailUrl,
                        Description = sourceVideo.Description,
                        PublishedDate = sourceVideo.PublishedDate,
                        DetailsUpdatedAtUtc = sourceVideo.DetailsUpdatedAtUtc,
                        MetadataUpdatedAtUtc = sourceVideo.MetadataUpdatedAtUtc
                    });
                    foreach (var sourceChapter in sourceVideo.Chapters.OrderBy(chapter => chapter.Position))
                    {
                        dbContext.VideoChapters.Add(new VideoChapter
                        {
                            Id = sourceChapter.Id,
                            VideoId = sourceVideo.Id,
                            Position = sourceChapter.Position,
                            Title = sourceChapter.Title,
                            StartTime = sourceChapter.StartTime,
                            EndTime = sourceChapter.EndTime
                        });
                    }
                }

                dbContext.PlaylistItems.Add(new PlaylistItem
                {
                    Id = sourceItem.Id,
                    PlaylistId = sourcePlaylist.Id,
                    VideoId = sourceVideo.Id,
                    Code = sourceItem.Code,
                    IsCodeCustom = sourceItem.IsCodeCustom,
                    CustomPlaceholder = sourceItem.CustomPlaceholder,
                    Position = sourceItem.Position,
                    Status = sourceItem.Status,
                    DownloadProgressPercent = sourceItem.DownloadProgressPercent,
                    VideoProgressPercent = sourceItem.VideoProgressPercent,
                    AudioProgressPercent = sourceItem.AudioProgressPercent,
                    EtaText = sourceItem.EtaText,
                    AddedAtUtc = sourceItem.AddedAtUtc
                });
            }

            foreach (var sourceJob in sourcePlaylist.Jobs)
            {
                // Paths from the exporting machine are not portable (the packaged app
                // also redirects LocalAppData). Point every restored job at this
                // machine's deterministic per-job log path instead, but only when the
                // backup actually carried task logs. Older backups could still contain
                // a log path with logs disabled; drop it so the job has no log entry.
                sourceJob.Job.LogPath = manifest.IncludesLogs
                    ? GetJobLogPath(sourceJob.Job.Id)
                    : null;
                dbContext.DownloadJobs.Add(sourceJob.Job);
                dbContext.JobSteps.AddRange(sourceJob.Steps);
            }
        }
    }

    private string GetJobLogPath(Guid jobId) =>
        Path.Combine(_logsDirectory, "jobs", jobId.ToString("N") + ".log");

    private static bool TryGetThumbnailExtension(string entryName, Guid playlistId, out string extension)
    {
        extension = string.Empty;
        if (!entryName.StartsWith(ThumbnailsEntryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = playlistId.ToString("N");
        var remainder = entryName[ThumbnailsEntryPrefix.Length..];
        if (!remainder.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = remainder[stem.Length..].ToLowerInvariant();
        if (!AllowedThumbnailExtensions.Contains(candidate))
        {
            return false;
        }

        extension = candidate;
        return true;
    }

    private static async Task AddFileEntryAsync(
        ZipArchive archive,
        string entryName,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var input = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81920,
            useAsync: true);
        await using var output = entry.Open();
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyArchiveEntryAsync(
        ZipArchiveEntry entry,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var input = entry.Open();
        await using var output = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private string? ResolveThumbnailSource(Playlist playlist)
    {
        if (!string.IsNullOrWhiteSpace(playlist.ThumbnailPath) &&
            Path.IsPathFullyQualified(playlist.ThumbnailPath) &&
            File.Exists(playlist.ThumbnailPath) &&
            AllowedThumbnailExtensions.Contains(Path.GetExtension(playlist.ThumbnailPath)))
        {
            return playlist.ThumbnailPath;
        }

        if (!Directory.Exists(_thumbnailDirectory))
        {
            return null;
        }

        return Directory.EnumerateFiles(_thumbnailDirectory, $"{playlist.Id:N}.*", SearchOption.TopDirectoryOnly)
            .Where(path => AllowedThumbnailExtensions.Contains(Path.GetExtension(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private bool TryResolveLogTarget(string entryName, out string targetPath)
    {
        targetPath = string.Empty;
        if (!entryName.StartsWith(LogsEntryPrefix, StringComparison.Ordinal) ||
            entryName.Contains('\\') ||
            entryName.Contains(':'))
        {
            return false;
        }

        var relative = entryName[LogsEntryPrefix.Length..].TrimEnd('/');
        if (relative.Length == 0 ||
            Path.IsPathRooted(relative) ||
            relative.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            return false;
        }

        var target = Path.GetFullPath(
            Path.Combine(_logsDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!EnsureChildPath(_logsDirectory, target))
        {
            return false;
        }

        targetPath = target;
        return true;
    }

    private static bool EnsureChildPath(string root, string path)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTerminal(DownloadJobStatus status) =>
        status is DownloadJobStatus.Completed or DownloadJobStatus.Failed or
            DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted;

    private static string ResolveAppDataDirectory(string databasePath)
    {
        var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath))
            ?? throw new InvalidOperationException("数据库路径无效。");
        return Directory.GetParent(databaseDirectory)?.FullName
            ?? throw new InvalidOperationException("无法确定应用数据目录。");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to delete backup temporary file: {exception}");
        }
    }

    private static void TryRestoreFile(string backupPath, string targetPath)
    {
        try
        {
            if (File.Exists(backupPath))
            {
                File.Move(backupPath, targetPath, overwrite: true);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to restore replaced log file: {exception}");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to delete backup temporary directory: {exception}");
        }
    }

    private sealed record LogFile(string FullPath, string RelativePath);

    private sealed record StagedLog(string StagedPath, string TargetPath);

    private sealed record ThumbnailFile(string FullPath, string EntryName);

    private sealed record StagedThumbnail(Guid PlaylistId, string StagedPath, string TargetPath);
}
