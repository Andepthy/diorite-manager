using DioriteManager.Application.Settings;
using DioriteManager.Application.Thumbnails;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Application.Synchronization;

public sealed record PlaylistSyncResult(
    bool IsSuccess,
    string? ErrorMessage,
    int AddedCount,
    int TotalItemCount,
    string? WarningMessage = null)
{
    public static PlaylistSyncResult Success(int addedCount, int totalItemCount, string? warningMessage = null) =>
        new(true, null, addedCount, totalItemCount, warningMessage);

    public static PlaylistSyncResult Failure(string errorMessage) =>
        new(false, errorMessage, 0, 0);
}

public interface IPlaylistSyncService
{
    Task<PlaylistSyncResult> SyncPlaylistAsync(Guid playlistId, CancellationToken cancellationToken = default);
}

public sealed class PlaylistSyncService(
    IPlaylistRepository playlistRepository,
    IYtDlpAdapter ytDlpAdapter,
    IAppSettingsService settingsService,
    IThumbnailDownloader thumbnailDownloader,
    TimeProvider? timeProvider = null) : IPlaylistSyncService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PlaylistSyncResult> SyncPlaylistAsync(
        Guid playlistId,
        CancellationToken cancellationToken = default)
    {
        var playlist = await playlistRepository
            .GetByIdWithItemsAsync(playlistId, cancellationToken)
            .ConfigureAwait(false);
        if (playlist is null)
        {
            return PlaylistSyncResult.Failure("未找到要同步的播放列表。");
        }

        if (string.IsNullOrWhiteSpace(playlist.SourceUrl))
        {
            return PlaylistSyncResult.Failure("该播放列表尚未配置 YouTube URL，请先编辑播放列表。");
        }

        if (PlaylistValidation.ValidateOptionalUrl(playlist.SourceUrl) is { } urlError)
        {
            return PlaylistSyncResult.Failure(urlError);
        }

        AppSettings settings;
        try
        {
            settings = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return PlaylistSyncResult.Failure($"读取 yt-dlp 设置失败：{exception.Message}");
        }

        YtDlpPlaylistInfo playlistInfo;
        try
        {
            playlistInfo = await ytDlpAdapter
                .GetPlaylistAsync(playlist.SourceUrl, settings.YtDlpPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return PlaylistSyncResult.Failure(exception.Message);
        }

        string? thumbnailPath = null;
        string? warningMessage = null;
        if (!string.IsNullOrWhiteSpace(playlistInfo.ThumbnailUrl))
        {
            try
            {
                thumbnailPath = await thumbnailDownloader
                    .DownloadAsync(playlistId, playlistInfo.ThumbnailUrl, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                warningMessage = $"播放列表缩略图更新失败：{exception.Message}";
            }
        }

        var entries = playlistInfo.Entries
            .Select(entry => new PlaylistSyncEntry(
                entry.ExternalId,
                entry.Title,
                entry.Duration,
                entry.Url,
                entry.ThumbnailUrl))
            .ToList();

        var storeResult = await playlistRepository.ApplySyncAsync(
            playlistId,
            Video.DefaultPlatform,
            entries,
            thumbnailPath,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        return storeResult.PlaylistFound
            ? PlaylistSyncResult.Success(storeResult.AddedCount, storeResult.TotalItemCount, warningMessage)
            : PlaylistSyncResult.Failure("未找到要同步的播放列表。");
    }
}
