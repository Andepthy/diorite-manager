using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Core.Abstractions;

/// <summary>
/// Lightweight summary used to populate the sidebar playlist list.
/// </summary>
public sealed record PlaylistSummary(
    Guid Id,
    string Name,
    int VideoCount,
    DateTimeOffset? LastSyncedAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? ThumbnailPath = null);

/// <summary>
/// Persistence boundary for playlists and their items.
/// </summary>
public interface IPlaylistRepository
{
    Task<IReadOnlyList<PlaylistSummary>> GetSummariesAsync(CancellationToken cancellationToken = default);

    Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> ExistsByNameAsync(string normalizedName, Guid? excludeId = null, CancellationToken cancellationToken = default);

    Task AddAsync(Playlist playlist, CancellationToken cancellationToken = default);

    Task UpdateAsync(Playlist playlist, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PlaylistSyncStoreResult> ApplySyncAsync(
        Guid playlistId,
        string platform,
        IReadOnlyList<PlaylistSyncEntry> entries,
        string? thumbnailPath,
        DateTimeOffset syncedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateItemMetadataAsync(
        Guid playlistId,
        Guid itemId,
        string? customCode,
        string? customPlaceholder,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateVideoDetailsAsync(
        Guid playlistId,
        Guid itemId,
        VideoDetailsUpdate details,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateItemStatusAsync(
        Guid playlistId,
        Guid itemId,
        PlaylistItemStatus status,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveItemAsync(
        Guid playlistId,
        Guid itemId,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);
}
