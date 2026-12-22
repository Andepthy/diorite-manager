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

    public async Task<bool> AddAsync(DownloadJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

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
        item.Status = PlaylistItemStatus.Queued;
        item.DownloadProgressPercent = null;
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
                    job.RetryOfJobId))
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
    public async Task<bool> UpdateAsync(DownloadJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Options);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == job.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        existing.Status = job.Status;
        existing.ProgressPercent = job.ProgressPercent;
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

        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(candidate => candidate.Id == existing.PlaylistItemId, cancellationToken)
            .ConfigureAwait(false);
        if (item is not null)
        {
            item.Status = ToItemStatus(existing.Status);
            if (existing.Status == DownloadJobStatus.Running)
            {
                item.DownloadProgressPercent = existing.ProgressPercent;
                item.EtaText = existing.EtaText;
            }
            else
            {
                item.DownloadProgressPercent = null;
                item.EtaText = null;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdateProgressAsync(
        Guid jobId,
        double progressPercent,
        string? etaText,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var normalizedPercent = Math.Clamp(progressPercent, 0, 100);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var job = await dbContext.DownloadJobs
            .FirstOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            .ConfigureAwait(false);
        if (job is null || job.Status != DownloadJobStatus.Running)
        {
            return false;
        }

        job.ProgressPercent = normalizedPercent;
        job.EtaText = etaText;

        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(candidate => candidate.Id == job.PlaylistItemId, cancellationToken)
            .ConfigureAwait(false);
        if (item is not null)
        {
            item.DownloadProgressPercent = normalizedPercent;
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

        var itemIds = jobs.Select(job => job.PlaylistItemId).Distinct().ToList();
        var items = await dbContext.PlaylistItems
            .Where(item => itemIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken)
            .ConfigureAwait(false);

        foreach (var job in jobs)
        {
            job.Status = DownloadJobStatus.Interrupted;
            job.FinishedAtUtc = timestampUtc;
            job.EtaText = null;
            job.RecoveryChecked = false;
            job.ErrorSummary = "应用在任务完成前退出，任务已标记为中断。";
            if (items.TryGetValue(job.PlaylistItemId, out var item))
            {
                item.Status = PlaylistItemStatus.Interrupted;
                item.DownloadProgressPercent = null;
                item.EtaText = null;
            }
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

    private static PlaylistItemStatus ToItemStatus(DownloadJobStatus status) => status switch
    {
        DownloadJobStatus.Pending or DownloadJobStatus.Queued => PlaylistItemStatus.Queued,
        DownloadJobStatus.Running or DownloadJobStatus.CancelRequested => PlaylistItemStatus.Downloading,
        DownloadJobStatus.Completed => PlaylistItemStatus.Completed,
        DownloadJobStatus.Failed => PlaylistItemStatus.Failed,
        DownloadJobStatus.Cancelled => PlaylistItemStatus.Cancelled,
        DownloadJobStatus.Interrupted => PlaylistItemStatus.Interrupted,
        _ => PlaylistItemStatus.NotDownloaded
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
    }
}
