namespace DioriteManager.Application.Thumbnails;

public interface IThumbnailDownloader
{
    /// <summary>
    /// Downloads a playlist thumbnail to a local cache and returns the local path.
    /// </summary>
    Task<string> DownloadAsync(Guid playlistId, string thumbnailUrl, CancellationToken cancellationToken = default);
}
