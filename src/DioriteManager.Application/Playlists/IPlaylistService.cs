using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;

namespace DioriteManager.Application.Playlists;

/// <summary>
/// Application service orchestrating playlist CRUD and validation.
/// </summary>
public interface IPlaylistService
{
    Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken cancellationToken = default);

    Task<PlaylistDetailDto?> GetPlaylistDetailAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<PlaylistDetailDto>> CreatePlaylistAsync(
        PlaylistInput input,
        CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<PlaylistDetailDto>> UpdatePlaylistAsync(
        Guid id,
        PlaylistInput input,
        CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<bool>> DeletePlaylistAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<PlaylistDetailDto>> UpdateVideoMetadataAsync(
        Guid playlistId,
        Guid itemId,
        string? customCode,
        string? customPlaceholder,
        CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<PlaylistDetailDto>> SetVideoStatusAsync(
        Guid playlistId,
        Guid itemId,
        PlaylistItemStatus status,
        CancellationToken cancellationToken = default);

    Task<PlaylistOperationResult<PlaylistDetailDto>> RemoveVideoAsync(
        Guid playlistId,
        Guid itemId,
        CancellationToken cancellationToken = default);
}
