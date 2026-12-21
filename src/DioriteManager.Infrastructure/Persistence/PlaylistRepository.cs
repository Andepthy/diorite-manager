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
                p.UpdatedAtUtc))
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

            dbContext.PlaylistItems.Add(new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = playlistId,
                VideoId = video.Id,
                Code = nextPosition.ToString("D2"),
                Position = nextPosition,
                Status = PlaylistItemStatus.NotDownloaded,
                AddedAtUtc = syncedAtUtc
            });
            nextPosition++;
            addedCount++;
        }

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
}
