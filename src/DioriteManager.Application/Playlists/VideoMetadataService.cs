using DioriteManager.Application.Settings;
using DioriteManager.Application.Synchronization;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Videos;

namespace DioriteManager.Application.Playlists;

public interface IVideoMetadataService
{
    Task<PlaylistOperationResult<PlaylistDetailDto>> RefreshVideoMetadataAsync(
        Guid playlistId,
        Guid itemId,
        CancellationToken cancellationToken = default);

    Task<VideoMetadataPopulateResult> PopulateMissingMetadataAsync(
        Guid playlistId,
        Action<PlaylistDetailDto>? onProgress = null,
        CancellationToken cancellationToken = default);
}

public sealed record VideoMetadataPopulateResult(
    int MissingCount,
    int UpdatedCount,
    int FailedCount)
{
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Refreshes the complete, per-video metadata through the configured yt-dlp executable.
/// Playlist sync stays lightweight, then missing descriptions, publication dates and
/// chapters are populated in the background. The explicit per-video refresh remains
/// available as a retry fallback.
/// </summary>
public sealed class VideoMetadataService(
    IPlaylistRepository playlistRepository,
    IYtDlpVideoMetadataProbe metadataProbe,
    IAppSettingsService settingsService,
    TimeProvider? timeProvider = null) : IVideoMetadataService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<VideoMetadataPopulateResult> PopulateMissingMetadataAsync(
        Guid playlistId,
        Action<PlaylistDetailDto>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var playlist = await playlistRepository
            .GetByIdWithItemsAsync(playlistId, cancellationToken)
            .ConfigureAwait(false);
        if (playlist is null)
        {
            return new VideoMetadataPopulateResult(0, 0, 0);
        }

        var pendingItemIds = playlist.Items
            .Where(item => item.Video is { DetailsUpdatedAtUtc: null } &&
                           !string.IsNullOrWhiteSpace(item.Video.Url))
            .OrderBy(item => item.Position)
            .Select(item => item.Id)
            .ToList();
        var updatedCount = 0;
        var failedCount = 0;
        var consecutiveFailures = 0;
        string? firstError = null;

        foreach (var itemId in pendingItemIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RefreshVideoMetadataAsync(playlistId, itemId, cancellationToken)
                .ConfigureAwait(false);
            if (result.IsSuccess && result.Value is not null)
            {
                updatedCount++;
                consecutiveFailures = 0;
                onProgress?.Invoke(result.Value);
                continue;
            }

            failedCount++;
            consecutiveFailures++;
            firstError ??= result.ErrorMessage ?? "未能获取该视频的信息。";
            if (consecutiveFailures >= 2)
            {
                // Configuration or network failures would otherwise spawn one probe
                // per remaining video and make the fallback button feel mandatory.
                break;
            }
        }

        return new VideoMetadataPopulateResult(pendingItemIds.Count, updatedCount, failedCount)
        {
            ErrorMessage = firstError
        };
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> RefreshVideoMetadataAsync(
        Guid playlistId,
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        var playlist = await playlistRepository
            .GetByIdWithItemsAsync(playlistId, cancellationToken)
            .ConfigureAwait(false);
        var item = playlist?.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        var video = item?.Video;
        if (playlist is null || item is null || video is null)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("未找到要刷新数据的视频。");
        }

        if (string.IsNullOrWhiteSpace(video.Url))
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("该视频缺少可用的 URL，无法重新获取数据。");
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
            return PlaylistOperationResult<PlaylistDetailDto>.Failure(
                $"读取 yt-dlp 设置失败：{DescribeException(exception)}");
        }

        YtDlpVideoMetadata metadata;
        try
        {
            metadata = await metadataProbe
                .GetVideoMetadataAsync(video.Url, settings.YtDlpPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure(
                $"重新获取视频数据失败：{DescribeException(exception)}");
        }

        var update = new VideoDetailsUpdate(
            metadata.Title,
            metadata.Duration,
            metadata.Url ?? video.Url,
            metadata.Description,
            metadata.PublishedDate,
            metadata.Chapters
                .Select(chapter => new VideoChapterUpdate(
                    chapter.Title,
                    chapter.StartTime,
                    chapter.EndTime))
                .ToList());
        var saved = await playlistRepository.UpdateVideoDetailsAsync(
            playlistId,
            itemId,
            update,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (!saved)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("保存视频元数据失败：视频或播放列表已不存在。");
        }

        var refreshed = await playlistRepository
            .GetByIdWithItemsAsync(playlistId, cancellationToken)
            .ConfigureAwait(false);
        return refreshed is null
            ? PlaylistOperationResult<PlaylistDetailDto>.Failure("播放列表已不存在。")
            : PlaylistOperationResult<PlaylistDetailDto>.Success(PlaylistService.MapToDetail(refreshed));
    }

    private static string DescribeException(Exception exception)
    {
        if (!string.IsNullOrWhiteSpace(exception.Message))
        {
            return exception.Message;
        }

        return $"{exception.GetType().Name}（HRESULT 0x{exception.HResult:X8}）";
    }
}
