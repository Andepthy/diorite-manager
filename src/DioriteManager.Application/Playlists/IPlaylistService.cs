using DioriteManager.Core.Abstractions;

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
}
