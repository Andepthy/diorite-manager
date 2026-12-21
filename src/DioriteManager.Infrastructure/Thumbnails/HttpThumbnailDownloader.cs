using System.Diagnostics;
using DioriteManager.Application.Thumbnails;

namespace DioriteManager.Infrastructure.Thumbnails;

/// <summary>
/// Downloads a playlist thumbnail into the local cache. Playlist sync treats failures
/// as a non-fatal warning so video metadata can still be saved.
/// </summary>
public sealed class HttpThumbnailDownloader(HttpClient httpClient, string cacheDirectory) : IThumbnailDownloader
{
    private const int MaximumBytes = 5 * 1024 * 1024;

    public async Task<string> DownloadAsync(
        Guid playlistId,
        string thumbnailUrl,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(thumbnailUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidDataException("播放列表缩略图地址无效。");
        }

        using var response = await httpClient
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"播放列表缩略图下载失败（HTTP {(int)response.StatusCode}）。");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (string.IsNullOrWhiteSpace(mediaType) || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("播放列表缩略图响应不是受支持的图片。");
        }

        var extension = mediaType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            _ => ".jpg"
        };

        Directory.CreateDirectory(cacheDirectory);
        var targetPath = Path.Combine(cacheDirectory, $"{playlistId:N}{extension}");
        var temporaryPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > MaximumBytes)
                    {
                        throw new InvalidDataException("播放列表缩略图超过 5 MB 上限。");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(temporaryPath, targetPath, overwrite: true);
            return targetPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Unable to delete temporary thumbnail file: {exception}");
                }
            }
        }
    }
}
