using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// EF Core SQLite implementation of <see cref="IPlaylistRepository"/>.
/// Uses short-lived DbContexts created per operation.
/// </summary>
public sealed class PlaylistRepository(IDbContextFactory<DioriteDbContext> contextFactory) : IPlaylistRepository
{
    public async Task<IReadOnlyList<PlaylistSummary>> GetSummariesAsync(CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await dbContext.Playlists
            .AsNoTracking()
            .OrderBy(p => p.CreatedAtUtc)
            .Select(p => new PlaylistSummary(
                p.Id,
                p.Name,
                p.Items.Count,
                p.LastSyncedAtUtc,
                p.CreatedAtUtc,
                p.UpdatedAtUtc,
                p.ThumbnailPath))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows;
    }

    public async Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await dbContext.Playlists
            .AsNoTracking()
            .Include(p => p.Items.OrderBy(i => i.Position))
                .ThenInclude(i => i.Video)
                    .ThenInclude(video => video!.Chapters)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> ExistsByNameAsync(
        string normalizedName,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lowered = normalizedName.ToLowerInvariant();
        var query = dbContext.Playlists.AsNoTracking();
        if (excludeId.HasValue)
        {
            query = query.Where(p => p.Id != excludeId.Value);
        }

        return await query
            .AnyAsync(p => p.Name.ToLower() == lowered, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddAsync(Playlist playlist, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        dbContext.Playlists.Add(playlist);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(Playlist playlist, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Playlists
            .FirstOrDefaultAsync(p => p.Id == playlist.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Playlist '{playlist.Id}' was not found.");

        existing.Name = playlist.Name;
        existing.SourceUrl = playlist.SourceUrl;
        existing.WorkingDirectory = playlist.WorkingDirectory;
        existing.SubtitleDirectory = playlist.SubtitleDirectory;
        existing.DescriptionTemplate = playlist.DescriptionTemplate;
        existing.TranslationPromptTemplate = playlist.TranslationPromptTemplate;
        existing.ThumbnailPath = playlist.ThumbnailPath;
        existing.UpdatedAtUtc = playlist.UpdatedAtUtc;
        existing.LastSyncedAtUtc = playlist.LastSyncedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Deletes only database records; never removes files or folders on disk.
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Playlists
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            return false;
        }

        dbContext.Playlists.Remove(existing);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<PlaylistSyncStoreResult> ApplySyncAsync(
        Guid playlistId,
        string platform,
        IReadOnlyList<PlaylistSyncEntry> entries,
        string? thumbnailPath,
        DateTimeOffset syncedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(platform);

        await using var dbContext = await contextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await dbContext.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var playlist = await dbContext.Playlists
            .Include(p => p.Items)
                .ThenInclude(i => i.Video)
            .FirstOrDefaultAsync(p => p.Id == playlistId, cancellationToken)
            .ConfigureAwait(false);
        if (playlist is null)
        {
            return new PlaylistSyncStoreResult(false, 0, 0);
        }

        var existingItemCount = playlist.Items.Count;
        var nextPosition = playlist.Items.Count == 0 ? 1 : playlist.Items.Max(item => item.Position) + 1;
        var existingVideoIds = playlist.Items.Select(item => item.VideoId).ToHashSet();
        var orderedItems = playlist.Items.OrderBy(item => item.Position).ToList();

        var externalIds = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ExternalId))
            .Select(entry => entry.ExternalId.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var videosByExternalId = (await dbContext.Videos
                .Where(video => video.Platform == platform && externalIds.Contains(video.ExternalId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(video => video.ExternalId, StringComparer.Ordinal);

        var addedCount = 0;
        var processedExternalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var externalId = entry.ExternalId?.Trim();
            if (string.IsNullOrWhiteSpace(externalId) || !processedExternalIds.Add(externalId))
            {
                continue;
            }

            if (!videosByExternalId.TryGetValue(externalId, out var video))
            {
                video = new Video
                {
                    Id = Guid.NewGuid(),
                    Platform = platform,
                    ExternalId = externalId,
                    Title = string.IsNullOrWhiteSpace(entry.Title) ? "(未知标题)" : entry.Title.Trim(),
                    Duration = entry.Duration,
                    Url = entry.Url,
                    ThumbnailUrl = entry.ThumbnailUrl,
                    MetadataUpdatedAtUtc = syncedAtUtc
                };
                dbContext.Videos.Add(video);
                videosByExternalId[externalId] = video;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(entry.Title))
                {
                    video.Title = entry.Title.Trim();
                }

                if (entry.Duration.HasValue)
                {
                    video.Duration = entry.Duration;
                }

                if (!string.IsNullOrWhiteSpace(entry.Url))
                {
                    video.Url = entry.Url;
                }

                if (!string.IsNullOrWhiteSpace(entry.ThumbnailUrl))
                {
                    video.ThumbnailUrl = entry.ThumbnailUrl;
                }

                video.MetadataUpdatedAtUtc = syncedAtUtc;
            }

            if (!existingVideoIds.Add(video.Id))
            {
                continue;
            }

            var newItem = new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = playlistId,
                VideoId = video.Id,
                Code = string.Empty,
                Position = nextPosition,
                Status = PlaylistItemStatus.NotDownloaded,
                AddedAtUtc = syncedAtUtc
            };
            dbContext.PlaylistItems.Add(newItem);
            orderedItems.Add(newItem);
            nextPosition++;
            addedCount++;
        }

        PlaylistCodePolicy.ReassignAutoCodes(orderedItems);

        if (!string.IsNullOrWhiteSpace(thumbnailPath))
        {
            playlist.ThumbnailPath = thumbnailPath;
        }

        playlist.LastSyncedAtUtc = syncedAtUtc;
        playlist.UpdatedAtUtc = syncedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new PlaylistSyncStoreResult(true, addedCount, existingItemCount + addedCount);
    }

    public async Task<bool> UpdateItemMetadataAsync(
        Guid playlistId,
        Guid itemId,
        string? customCode,
        string? customPlaceholder,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var playlist = await dbContext.Playlists
            .Include(candidate => candidate.Items)
            .FirstOrDefaultAsync(candidate => candidate.Id == playlistId, cancellationToken)
            .ConfigureAwait(false);
        var item = playlist?.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        if (playlist is null || item is null)
        {
            return false;
        }

        var normalizedCode = PlaylistCodePolicy.NormalizeCustomCode(customCode);
        if (normalizedCode is not null)
        {
            var duplicate = playlist.Items.Any(candidate =>
                candidate.Id != item.Id &&
                candidate.IsCodeCustom &&
                string.Equals(candidate.Code, normalizedCode, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                return false;
            }
        }

        item.IsCodeCustom = normalizedCode is not null;
        item.Code = normalizedCode ?? string.Empty;
        item.CustomPlaceholder = string.IsNullOrWhiteSpace(customPlaceholder) ? null : customPlaceholder.Trim();
        PlaylistCodePolicy.ReassignAutoCodes(playlist.Items.OrderBy(candidate => candidate.Position).ToList());
        playlist.UpdatedAtUtc = updatedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdateVideoDetailsAsync(
        Guid playlistId,
        Guid itemId,
        VideoDetailsUpdate details,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(details);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await dbContext.PlaylistItems
            .Include(candidate => candidate.Video)
                .ThenInclude(video => video!.Chapters)
            .FirstOrDefaultAsync(
                candidate => candidate.Id == itemId && candidate.PlaylistId == playlistId,
                cancellationToken)
            .ConfigureAwait(false);
        var playlist = await dbContext.Playlists
            .FirstOrDefaultAsync(candidate => candidate.Id == playlistId, cancellationToken)
            .ConfigureAwait(false);
        if (item?.Video is null || playlist is null)
        {
            return false;
        }

        var video = item.Video;
        video.Title = details.Title;
        video.Duration = details.Duration;
        video.Url = details.Url;
        video.Description = details.Description;
        video.PublishedDate = details.PublishedDate;
        video.DetailsUpdatedAtUtc = updatedAtUtc;
        video.MetadataUpdatedAtUtc = updatedAtUtc;

        dbContext.VideoChapters.RemoveRange(video.Chapters);
        for (var index = 0; index < details.Chapters.Count; index++)
        {
            var chapter = details.Chapters[index];
            dbContext.VideoChapters.Add(new VideoChapter
            {
                Id = Guid.NewGuid(),
                VideoId = video.Id,
                Position = index,
                Title = chapter.Title,
                StartTime = chapter.StartTime,
                EndTime = chapter.EndTime
            });
        }

        playlist.UpdatedAtUtc = updatedAtUtc;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpdateItemStatusAsync(
        Guid playlistId,
        Guid itemId,
        PlaylistItemStatus status,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var playlist = await dbContext.Playlists
            .FirstOrDefaultAsync(candidate => candidate.Id == playlistId, cancellationToken)
            .ConfigureAwait(false);
        var item = await dbContext.PlaylistItems
            .FirstOrDefaultAsync(
                candidate => candidate.Id == itemId && candidate.PlaylistId == playlistId,
                cancellationToken)
            .ConfigureAwait(false);
        if (playlist is null || item is null)
        {
            return false;
        }

        var hasActiveJob = await dbContext.DownloadJobs.AnyAsync(
            job => job.PlaylistItemId == itemId &&
                   (job.Status == Core.Jobs.DownloadJobStatus.Pending ||
                    job.Status == Core.Jobs.DownloadJobStatus.Queued ||
                    job.Status == Core.Jobs.DownloadJobStatus.Running ||
                    job.Status == Core.Jobs.DownloadJobStatus.CancelRequested),
            cancellationToken).ConfigureAwait(false);
        if (hasActiveJob)
        {
            return false;
        }

        item.Status = status;
        item.DownloadProgressPercent = null;
        item.VideoProgressPercent = null;
        item.AudioProgressPercent = null;
        item.EtaText = null;
        playlist.UpdatedAtUtc = updatedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RemoveItemAsync(
        Guid playlistId,
        Guid itemId,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var playlist = await dbContext.Playlists
            .Include(candidate => candidate.Items)
            .FirstOrDefaultAsync(candidate => candidate.Id == playlistId, cancellationToken)
            .ConfigureAwait(false);
        var item = playlist?.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        if (playlist is null || item is null)
        {
            return false;
        }

        var hasActiveJob = await dbContext.DownloadJobs.AnyAsync(
            job => job.PlaylistItemId == itemId &&
                   (job.Status == Core.Jobs.DownloadJobStatus.Pending ||
                    job.Status == Core.Jobs.DownloadJobStatus.Queued ||
                    job.Status == Core.Jobs.DownloadJobStatus.Running ||
                    job.Status == Core.Jobs.DownloadJobStatus.CancelRequested),
            cancellationToken).ConfigureAwait(false);
        if (hasActiveJob)
        {
            return false;
        }

        playlist.Items.Remove(item);
        dbContext.PlaylistItems.Remove(item);
        PlaylistCodePolicy.ReassignAutoCodes(playlist.Items.OrderBy(candidate => candidate.Position).ToList());
        playlist.UpdatedAtUtc = updatedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
