using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Persistence;

public sealed class JobRepository(IDbContextFactory<DioriteDbContext> contextFactory) : IJobRepository
{
    public async Task<bool> HasActiveJobAsync(Guid playlistItemId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .AnyAsync(
                job => job.PlaylistItemId == playlistItemId &&
                       (job.Status == DownloadJobStatus.Pending ||
                        job.Status == DownloadJobStatus.Queued ||
                        job.Status == DownloadJobStatus.Running ||
                        job.Status == DownloadJobStatus.CancelRequested),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> AddAsync(
        DownloadJob job,
        IReadOnlyList<JobStep> initialSteps,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(initialSteps);
        if (initialSteps.Count == 0 ||
            initialSteps.Any(step => step.JobId != job.Id) ||
            initialSteps.Select(step => step.Sequence).Distinct().Count() != initialSteps.Count)
        {
            throw new InvalidOperationException("任务必须包含属于该任务的初始步骤，且顺序不能重复。");
        }

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(
                candidate => candidate.Id == job.PlaylistItemId && candidate.PlaylistId == job.PlaylistId,
                cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return false;
        }

        if (await dbContext.DownloadJobs.AnyAsync(
                existing => existing.PlaylistItemId == job.PlaylistItemId &&
                            (existing.Status == DownloadJobStatus.Pending ||
                             existing.Status == DownloadJobStatus.Queued ||
                             existing.Status == DownloadJobStatus.Running ||
                             existing.Status == DownloadJobStatus.CancelRequested),
                cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        job.Status = DownloadJobStatus.Queued;
        job.PlaylistId = item.PlaylistId;
        job.VideoId = item.VideoId;
        dbContext.DownloadJobs.Add(job);
        dbContext.JobSteps.AddRange(initialSteps);

        item.Status = ToInitialItemStatus(initialSteps);
        item.DownloadProgressPercent = null;
        item.VideoProgressPercent = null;
        item.AudioProgressPercent = null;
        item.EtaText = null;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(job => job.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (job is null ||
            job.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
                DownloadJobStatus.Running or DownloadJobStatus.CancelRequested)
        {
            return false;
        }

        dbContext.DownloadJobs.Remove(job);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<DownloadJobContext?> GetContextAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await dbContext.DownloadJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        var item = await dbContext.PlaylistItems
            .AsNoTracking()
            .Include(candidate => candidate.Video)
            .FirstOrDefaultAsync(candidate => candidate.Id == job.PlaylistItemId, cancellationToken)
            .ConfigureAwait(false);
        var playlist = await dbContext.Playlists
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == job.PlaylistId, cancellationToken)
            .ConfigureAwait(false);
        if (item?.Video is null || playlist is null)
        {
            return null;
        }

        return new DownloadJobContext(job, playlist, item, item.Video);
    }

    public async Task<PlaylistItemContext?> GetItemContextAsync(
        Guid playlistItemId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await dbContext.PlaylistItems
            .AsNoTracking()
            .Include(candidate => candidate.Video)
            .FirstOrDefaultAsync(candidate => candidate.Id == playlistItemId, cancellationToken)
            .ConfigureAwait(false);
        if (item?.Video is null)
        {
            return null;
        }

        var playlist = await dbContext.Playlists
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == item.PlaylistId, cancellationToken)
            .ConfigureAwait(false);
        return playlist is null ? null : new PlaylistItemContext(playlist, item, item.Video);
    }

    public async Task<IReadOnlyList<DownloadJob>> GetQueuedAsync(CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .Where(job => job.Status == DownloadJobStatus.Queued)
            .OrderBy(job => job.CreatedAtUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DownloadJob>> GetRecentAsync(int take, CancellationToken cancellationToken = default)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .OrderByDescending(job => job.CreatedAtUtc)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DownloadJobSummary>> GetRecentSummariesAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await (
                from job in dbContext.DownloadJobs.AsNoTracking()
                join video in dbContext.Videos.AsNoTracking() on job.VideoId equals video.Id
                join playlist in dbContext.Playlists.AsNoTracking() on job.PlaylistId equals playlist.Id
                join item in dbContext.PlaylistItems.AsNoTracking() on job.PlaylistItemId equals item.Id
                orderby job.CreatedAtUtc descending
                select new DownloadJobSummary(
                    job.Id,
                    job.PlaylistId,
                    job.PlaylistItemId,
                    job.VideoId,
                    video.Title,
                    playlist.Name,
                    item.Code,
                    job.Status,
                    job.AttemptNumber,
                    job.ExitCode,
                    job.ProgressPercent,
                    job.EtaText,
                    job.ErrorSummary,
                    job.LogPath,
                    job.CreatedAtUtc,
                    job.StartedAtUtc,
                    job.FinishedAtUtc,
                    job.RetryOfJobId,
                    job.VideoProgressPercent,
                    job.AudioProgressPercent))
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> GetMaxAttemptNumberAsync(Guid playlistItemId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .Where(job => job.PlaylistItemId == playlistItemId)
            .Select(job => (int?)job.AttemptNumber)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0;
    }

    public async Task<IReadOnlyList<DownloadJob>> GetInterruptedPendingRecoveryAsync(
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.DownloadJobs
            .AsNoTracking()
            .Where(job => job.Status == DownloadJobStatus.Interrupted && !job.RecoveryChecked)
            .OrderBy(job => job.FinishedAtUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
    public async Task<bool> UpdateAsync(
        DownloadJob job,
        IReadOnlyList<JobStep>? steps = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Options);
        if (steps is not null && steps.Any(step => step.JobId != job.Id))
        {
            throw new InvalidOperationException("步骤不属于要更新的任务。");
        }

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == job.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        existing.Status = job.Status;
        existing.TranscriptionVadFilter = job.TranscriptionVadFilter;
        existing.TranscriptionUseBatched = job.TranscriptionUseBatched;
        existing.TranscriptionModel = job.TranscriptionModel;
        existing.TranscriptionLanguage = job.TranscriptionLanguage;
        existing.TranscriptionOutputPath = job.TranscriptionOutputPath;
        existing.TranslationProfileId = job.TranslationProfileId;
        existing.TranslationProfileName = job.TranslationProfileName;
        existing.TranslationApiBase = job.TranslationApiBase;
        existing.TranslationModel = job.TranslationModel;
        existing.TranslationBatchSize = job.TranslationBatchSize;
        existing.TranslationThreadCount = job.TranslationThreadCount;
        existing.TranslationTargetLanguage = job.TranslationTargetLanguage;
        existing.TranslationPrompt = job.TranslationPrompt;
        existing.TranslationCustomReplacementsEnabled = job.TranslationCustomReplacementsEnabled;
        existing.TranslationSanitizeEnabled = job.TranslationSanitizeEnabled;
        existing.TranslationTraditionalToSimplifiedEnabled = job.TranslationTraditionalToSimplifiedEnabled;
        existing.TranslationCustomReplacements = job.TranslationCustomReplacements;
        existing.TranslationOutputPath = job.TranslationOutputPath;
        existing.ProgressPercent = job.ProgressPercent;
        existing.VideoProgressPercent = job.VideoProgressPercent;
        existing.AudioProgressPercent = job.AudioProgressPercent;
        existing.EtaText = job.EtaText;
        existing.ErrorSummary = job.ErrorSummary;
        existing.LogPath = job.LogPath;
        existing.ExitCode = job.ExitCode;
        existing.AttemptNumber = job.AttemptNumber;
        existing.RetryOfJobId = job.RetryOfJobId;
        existing.RecoveryChecked = job.RecoveryChecked;
        existing.StartedAtUtc = job.StartedAtUtc;
        existing.FinishedAtUtc = job.FinishedAtUtc;
        CopyOptions(job.Options, existing.Options);

        var storedSteps = await dbContext.JobSteps
            .Where(candidate => candidate.JobId == job.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (steps is not null)
        {
            foreach (var step in steps)
            {
                var existingStep = storedSteps.FirstOrDefault(candidate => candidate.Id == step.Id);
                if (existingStep is null)
                {
                    dbContext.JobSteps.Add(step);
                    storedSteps.Add(step);
                }
                else
                {
                    existingStep.StepType = step.StepType;
                    existingStep.Sequence = step.Sequence;
                    existingStep.Status = step.Status;
                    existingStep.ToolName = step.ToolName;
                    existingStep.ExitCode = step.ExitCode;
                    existingStep.ErrorSummary = step.ErrorSummary;
                    existingStep.StartedAtUtc = step.StartedAtUtc;
                    existingStep.FinishedAtUtc = step.FinishedAtUtc;
                }
            }
        }

        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(candidate => candidate.Id == existing.PlaylistItemId, cancellationToken)
            .ConfigureAwait(false);
        if (item is not null)
        {
            item.Status = ToItemStatus(existing.Status, storedSteps);
            var activeStep = storedSteps
                .OrderBy(step => step.Sequence)
                .FirstOrDefault(step => step.Status == JobStepStatus.Running);
            var isDownloadActive = activeStep?.StepType == JobStepType.Download;
            if (existing.Status == DownloadJobStatus.Running && isDownloadActive)
            {
                item.DownloadProgressPercent = existing.ProgressPercent;
                item.VideoProgressPercent = existing.VideoProgressPercent;
                item.AudioProgressPercent = existing.AudioProgressPercent;
                item.EtaText = existing.EtaText;
            }
            else
            {
                item.DownloadProgressPercent = null;
                item.VideoProgressPercent = null;
                item.AudioProgressPercent = null;
                item.EtaText = null;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<JobStep>> GetStepsAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.JobSteps
            .AsNoTracking()
            .Where(step => step.JobId == jobId)
            .OrderBy(step => step.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JobStepSummary>> GetStepSummariesAsync(
        IReadOnlyCollection<Guid> jobIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobIds);
        if (jobIds.Count == 0)
        {
            return [];
        }

        if (jobIds.Count > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(jobIds), "一次最多查询 200 个任务的步骤。");
        }

        var ids = jobIds.Distinct().ToList();
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.JobSteps
            .AsNoTracking()
            .Where(step => ids.Contains(step.JobId))
            .OrderBy(step => step.JobId)
            .ThenBy(step => step.Sequence)
            .Select(step => new JobStepSummary(
                step.Id,
                step.JobId,
                step.StepType,
                step.Sequence,
                step.Status,
                step.ToolName,
                step.ExitCode,
                step.ErrorSummary,
                step.StartedAtUtc,
                step.FinishedAtUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> UpdateProgressAsync(
        Guid jobId,
        double progressPercent,
        string? etaText,
        DateTimeOffset updatedAtUtc,
        double? videoProgressPercent = null,
        double? audioProgressPercent = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedPercent = Math.Clamp(progressPercent, 0, 100);
        double? normalizedVideo = videoProgressPercent.HasValue
            ? Math.Clamp(videoProgressPercent.Value, 0, 100)
            : null;
        double? normalizedAudio = audioProgressPercent.HasValue
            ? Math.Clamp(audioProgressPercent.Value, 0, 100)
            : null;

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null || job.Status != DownloadJobStatus.Running)
        {
            return false;
        }

        job.ProgressPercent = normalizedPercent;
        job.VideoProgressPercent = normalizedVideo;
        job.AudioProgressPercent = normalizedAudio;
        job.EtaText = etaText;

        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(candidate => candidate.Id == job.PlaylistItemId, cancellationToken)
            .ConfigureAwait(false);
        if (item is not null)
        {
            item.DownloadProgressPercent = normalizedPercent;
            item.VideoProgressPercent = normalizedVideo;
            item.AudioProgressPercent = normalizedAudio;
            item.EtaText = etaText;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<int> MarkInterruptedAsync(DateTimeOffset timestampUtc, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var jobs = await dbContext.DownloadJobs
            .Where(job => job.Status == DownloadJobStatus.Running || job.Status == DownloadJobStatus.CancelRequested)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (jobs.Count == 0)
        {
            return 0;
        }

        const string interruptedMessage = "应用在任务完成前退出，任务已标记为中断。";
        var itemIds = jobs.Select(job => job.PlaylistItemId).Distinct().ToList();
        var items = await dbContext.PlaylistItems
            .Where(item => itemIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken)
            .ConfigureAwait(false);

        foreach (var job in jobs)
        {
            job.Status = DownloadJobStatus.Interrupted;
            job.FinishedAtUtc = timestampUtc;
            job.ProgressPercent = null;
            job.VideoProgressPercent = null;
            job.AudioProgressPercent = null;
            job.EtaText = null;
            job.RecoveryChecked = false;
            job.ErrorSummary = interruptedMessage;
            if (items.TryGetValue(job.PlaylistItemId, out var item))
            {
                item.Status = PlaylistItemStatus.Interrupted;
                item.DownloadProgressPercent = null;
                item.VideoProgressPercent = null;
                item.AudioProgressPercent = null;
                item.EtaText = null;
            }
        }

        var jobIds = jobs.Select(job => job.Id).ToList();
        var steps = await dbContext.JobSteps
            .Where(step => jobIds.Contains(step.JobId) &&
                           step.Status == JobStepStatus.Running)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var step in steps)
        {
            step.Interrupt(timestampUtc, interruptedMessage);
        }

        var queuedSteps = await dbContext.JobSteps
            .Where(step => jobIds.Contains(step.JobId) && step.Status == JobStepStatus.Queued)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var step in queuedSteps)
        {
            step.Skip(timestampUtc, "任务中断，未执行。");
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return jobs.Count;
    }

    public async Task SetRecoveryNoteAsync(
        Guid jobId,
        string errorSummary,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return;
        }

        job.ErrorSummary = errorSummary.Length <= 2048 ? errorSummary : errorSummary[..2048];
        job.RecoveryChecked = true;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static PlaylistItemStatus ToInitialItemStatus(IReadOnlyList<JobStep> steps)
    {
        return steps
            .OrderBy(step => step.Sequence)
            .FirstOrDefault()?
            .StepType switch
        {
            JobStepType.Transcribe => PlaylistItemStatus.Transcribing,
            JobStepType.Translate => PlaylistItemStatus.Translating,
            _ => PlaylistItemStatus.Queued
        };
    }

    private static PlaylistItemStatus ToItemStatus(
        DownloadJobStatus status,
        IReadOnlyList<JobStep> steps)
    {
        var ordered = steps.OrderBy(step => step.Sequence).ToList();
        var activeStep = ordered.FirstOrDefault(step => step.Status == JobStepStatus.Running)
            ?? ordered.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
        return status switch
        {
            DownloadJobStatus.Pending or DownloadJobStatus.Queued =>
                ToStageItemStatus(activeStep?.StepType, queued: true),
            DownloadJobStatus.Running or DownloadJobStatus.CancelRequested =>
                ToStageItemStatus(activeStep?.StepType, queued: false),
            DownloadJobStatus.Completed => PlaylistItemStatus.Completed,
            DownloadJobStatus.Failed => PlaylistItemStatus.Failed,
            DownloadJobStatus.Cancelled => PlaylistItemStatus.Cancelled,
            DownloadJobStatus.Interrupted => PlaylistItemStatus.Interrupted,
            _ => PlaylistItemStatus.NotDownloaded
        };
    }

    private static PlaylistItemStatus ToStageItemStatus(JobStepType? stage, bool queued) => stage switch
    {
        JobStepType.Download => queued ? PlaylistItemStatus.Queued : PlaylistItemStatus.Downloading,
        JobStepType.Transcribe => PlaylistItemStatus.Transcribing,
        JobStepType.Translate => PlaylistItemStatus.Translating,
        _ => queued ? PlaylistItemStatus.Queued : PlaylistItemStatus.Downloading
    };

    private static void CopyOptions(DownloadJobOptions source, DownloadJobOptions target)
    {
        target.DownloadVideo = source.DownloadVideo;
        target.DownloadThumbnail = source.DownloadThumbnail;
        target.DownloadDescription = source.DownloadDescription;
        target.IncludeVideoStream = source.IncludeVideoStream;
        target.VideoCodec = source.VideoCodec;
        target.VideoQuality = source.VideoQuality;
        target.IncludeAudioStream = source.IncludeAudioStream;
        target.AudioCodec = source.AudioCodec;
        target.AudioQuality = source.AudioQuality;
        target.VideoFormatId = source.VideoFormatId;
        target.AudioFormatId = source.AudioFormatId;
        target.VideoFormatSizeBytes = source.VideoFormatSizeBytes;
        target.AudioFormatSizeBytes = source.AudioFormatSizeBytes;
        target.KeepIntermediateFiles = source.KeepIntermediateFiles;
    }
}
