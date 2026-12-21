namespace DioriteManager.Core.Playlists;

/// <summary>
/// Video metadata obtained from an external playlist source before it is persisted.
/// </summary>
public sealed record PlaylistSyncEntry(
    string ExternalId,
    string Title,
    TimeSpan? Duration = null,
    string? Url = null,
    string? ThumbnailUrl = null);

/// <summary>
/// Outcome of atomically merging remote playlist entries into local storage.
/// </summary>
public sealed record PlaylistSyncStoreResult(
    bool PlaylistFound,
    int AddedCount,
    int TotalItemCount);
