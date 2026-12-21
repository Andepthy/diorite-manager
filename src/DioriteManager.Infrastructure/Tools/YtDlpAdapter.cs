using System.Text.Json;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Synchronization;

namespace DioriteManager.Infrastructure.Tools;

/// <summary>
/// Translates playlist metadata requests to yt-dlp arguments and converts its
/// version-dependent JSON into the application's own models.
/// </summary>
public sealed class YtDlpAdapter(IProcessRunner processRunner) : IYtDlpAdapter
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    public async Task<YtDlpPlaylistInfo> GetPlaylistAsync(
        string sourceUrl,
        string? configuredExecutablePath,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("YouTube URL 必须是有效的 http 或 https 地址。");
        }

        var executablePath = ResolveExecutable(configuredExecutablePath);
        var workingDirectory = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory;
        var arguments = new[]
        {
            "--flat-playlist",
            "--skip-download",
            "--dump-single-json",
            "--no-warnings",
            "--no-progress",
            "--encoding",
            "utf-8",
            "--",
            sourceUrl
        };

        var result = await processRunner.RunAsync(
            new ProcessRunRequest(executablePath, arguments, workingDirectory, DefaultTimeout),
            cancellationToken).ConfigureAwait(false);

        if (result.Status == ProcessRunStatus.TimedOut)
        {
            throw new TimeoutException("yt-dlp 获取播放列表超时。");
        }

        if (result.ExitCode != 0)
        {
            var detail = SummarizeError(result.StandardError, result.StandardOutput);
            throw new InvalidOperationException(
                $"yt-dlp 执行失败（退出码 {result.ExitCode?.ToString() ?? "未知"}）：{detail}");
        }

        return Parse(result.StandardOutput);
    }

    public static string ResolveExecutable(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(expanded))
            {
                throw new InvalidOperationException("yt-dlp 路径必须是绝对路径，或留空以从 PATH 调用。");
            }

            if (!File.Exists(expanded))
            {
                throw new FileNotFoundException($"找不到 yt-dlp：{expanded}。请在“设置”中检查路径。");
            }

            return Path.GetFullPath(expanded);
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var rawDirectory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            foreach (var candidateName in new[] { "yt-dlp.exe", "yt-dlp" })
            {
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(directory, candidateName));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException(
            "未找到 yt-dlp。请在“设置”中填写 yt-dlp 路径，或确保 yt-dlp 可在 PATH 中调用。");
    }

    public static YtDlpPlaylistInfo Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("entries", out var entriesElement) ||
                entriesElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("yt-dlp 返回的 JSON 不包含播放列表条目；请确认 URL 指向播放列表。");
            }

            var result = new List<YtDlpPlaylistEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entryElement in entriesElement.EnumerateArray())
            {
                if (entryElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var externalId = GetString(entryElement, "id");
                if (string.IsNullOrWhiteSpace(externalId) || !seen.Add(externalId))
                {
                    continue;
                }

                var title = GetString(entryElement, "title");
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = "(未知标题)";
                }

                var seconds = GetFiniteDouble(entryElement, "duration");
                TimeSpan? duration = seconds is >= 0 and <= 9_000_000_000_000
                    ? TimeSpan.FromSeconds(seconds.Value)
                    : null;
                var url = GetString(entryElement, "webpage_url") ?? GetString(entryElement, "url");
                var thumbnailUrl = GetString(entryElement, "thumbnail") ?? GetLastThumbnailUrl(entryElement);

                result.Add(new YtDlpPlaylistEntry(externalId, title, duration, url, thumbnailUrl));
            }

            if (entriesElement.GetArrayLength() > 0 && result.Count == 0)
            {
                throw new InvalidDataException("yt-dlp 返回的视频条目缺少有效标识。");
            }

            var playlistTitle = GetString(root, "title");
            var playlistThumbnail = GetString(root, "thumbnail") ?? GetLastThumbnailUrl(root) ??
                result.Select(entry => entry.ThumbnailUrl).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));
            return new YtDlpPlaylistInfo(playlistTitle, playlistThumbnail, result);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"yt-dlp 返回的 JSON 无法解析：{exception.Message}", exception);
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;
    }

    private static double? GetFiniteDouble(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out var number) || double.IsNaN(number) || double.IsInfinity(number))
        {
            return null;
        }

        return number;
    }

    private static string? GetLastThumbnailUrl(JsonElement element)
    {
        if (!element.TryGetProperty("thumbnails", out var thumbnails) ||
            thumbnails.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        for (var index = thumbnails.GetArrayLength() - 1; index >= 0; index--)
        {
            var thumbnail = thumbnails[index];
            if (thumbnail.ValueKind == JsonValueKind.Object &&
                GetString(thumbnail, "url") is { Length: > 0 } url)
            {
                return url;
            }
        }

        return null;
    }

    private static string SummarizeError(string standardError, string standardOutput)
    {
        var lines = (string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = string.Join(" | ", lines.TakeLast(3));
        if (string.IsNullOrWhiteSpace(summary))
        {
            return "无错误输出。";
        }

        return summary.Length <= 500 ? summary : summary[..500] + "…";
    }
}
