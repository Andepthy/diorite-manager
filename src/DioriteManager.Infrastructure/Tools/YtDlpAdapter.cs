using System.Globalization;
using System.Text.Json;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Synchronization;

namespace DioriteManager.Infrastructure.Tools;

/// <summary>
/// Translates playlist metadata requests to yt-dlp arguments and converts its
/// version-dependent JSON into the application's own models.
/// </summary>
public sealed class YtDlpAdapter(IProcessRunner processRunner) : IYtDlpAdapter, IYtDlpFormatProbe, IYtDlpVideoMetadataProbe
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

    public async Task<YtDlpFormatCatalog> GetVideoFormatsAsync(
        string videoUrl,
        string? configuredExecutablePath,
        CancellationToken cancellationToken = default)
    {
        var json = await GetSingleVideoJsonAsync(
                videoUrl,
                configuredExecutablePath,
                "获取可用格式",
                cancellationToken)
            .ConfigureAwait(false);
        return ParseFormats(json);
    }

    public async Task<YtDlpVideoMetadata> GetVideoMetadataAsync(
        string videoUrl,
        string? configuredExecutablePath,
        CancellationToken cancellationToken = default)
    {
        var json = await GetSingleVideoJsonAsync(
                videoUrl,
                configuredExecutablePath,
                "重新获取视频数据",
                cancellationToken)
            .ConfigureAwait(false);
        return ParseVideoMetadata(json);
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

    public static YtDlpFormatCatalog ParseFormats(string json)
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
                !root.TryGetProperty("formats", out var formats) ||
                formats.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("yt-dlp 返回的 JSON 不包含视频格式列表。");
            }

            var videoCandidates = new List<(YtDlpVideoFormat Format, string Protocol)>();
            var audioCandidates = new List<(YtDlpAudioFormat Format, string Protocol)>();
            foreach (var element in formats.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var formatId = GetString(element, "format_id");
                if (!IsSafeFormatId(formatId))
                {
                    continue;
                }

                var vcodec = GetString(element, "vcodec");
                var acodec = GetString(element, "acodec");
                var hasVideo = !IsNoneCodec(vcodec);
                var hasAudio = !IsNoneCodec(acodec);
                var protocol = GetString(element, "protocol") ?? string.Empty;
                var container = GetString(element, "ext") ?? string.Empty;

                if (hasVideo && !hasAudio)
                {
                    var height = GetFiniteDouble(element, "height");
                    var fileSize = GetFileSize(element);
                    videoCandidates.Add((
                        new YtDlpVideoFormat(
                            formatId!,
                            NormalizeVideoCodec(vcodec!),
                            height is > 0 and <= 100_000 ? (int)Math.Round(height.Value) : null,
                            GetFiniteDouble(element, "fps"),
                            container,
                            GetFiniteDouble(element, "tbr"),
                            fileSize.Bytes,
                            fileSize.IsApproximate),
                        protocol));
                }
                else if (!hasVideo && hasAudio)
                {
                    var fileSize = GetFileSize(element);
                    audioCandidates.Add((
                        new YtDlpAudioFormat(
                            formatId!,
                            NormalizeAudioCodec(acodec!),
                            GetFiniteDouble(element, "abr"),
                            container,
                            GetFiniteDouble(element, "asr"),
                            fileSize.Bytes,
                            fileSize.IsApproximate),
                        protocol));
                }
            }

            var directVideos = videoCandidates.Where(candidate => IsDirectProtocol(candidate.Protocol)).ToList();
            var videoPool = directVideos.Count > 0 ? directVideos : videoCandidates;
            var videos = videoPool
                .Select(candidate => candidate.Format)
                .OrderByDescending(format => format.Height ?? 0)
                .ThenByDescending(format => format.Fps ?? 0)
                .ThenByDescending(format => format.BitrateKbps ?? 0)
                .ThenBy(format => format.Codec, StringComparer.Ordinal)
                .ToList();
            var audioWithBitrate = audioCandidates.Where(candidate => candidate.Format.BitrateKbps is > 0).ToList();
            var audioPool = audioWithBitrate.Count > 0 ? audioWithBitrate : audioCandidates;
            var directAudios = audioPool.Where(candidate => IsDirectProtocol(candidate.Protocol)).ToList();
            if (directAudios.Count > 0)
            {
                audioPool = directAudios;
            }

            var audios = audioPool
                .Select(candidate => candidate.Format)
                .OrderByDescending(format => format.BitrateKbps ?? 0)
                .ThenBy(format => format.Codec, StringComparer.Ordinal)
                .ToList();

            return new YtDlpFormatCatalog(
                GetString(root, "title") ?? "(未知标题)",
                videos,
                audios);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"yt-dlp 返回的格式 JSON 无法解析：{exception.Message}", exception);
        }
    }

    public static YtDlpVideoMetadata ParseVideoMetadata(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("entries", out _))
            {
                throw new InvalidDataException("yt-dlp 返回的 JSON 不是单个视频详情。");
            }

            var externalId = GetString(root, "id");
            if (string.IsNullOrWhiteSpace(externalId))
            {
                throw new InvalidDataException("yt-dlp 返回的视频详情缺少有效标识。");
            }

            var title = GetString(root, "title");
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "(未知标题)";
            }

            var duration = GetPlayableTimeSpan(root, "duration");
            var url = GetString(root, "webpage_url") ?? GetString(root, "url");
            var description = root.TryGetProperty("description", out var descriptionElement) &&
                              descriptionElement.ValueKind == JsonValueKind.String
                ? descriptionElement.GetString()
                : null;

            return new YtDlpVideoMetadata(
                externalId,
                title,
                duration,
                url,
                description,
                ParsePublishedDate(root),
                ParseChapters(root));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"yt-dlp 返回的视频详情 JSON 无法解析：{exception.Message}", exception);
        }
    }

    private async Task<string> GetSingleVideoJsonAsync(
        string videoUrl,
        string? configuredExecutablePath,
        string operation,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("视频 URL 必须是有效的 http 或 https 地址。");
        }

        var executablePath = ResolveExecutable(configuredExecutablePath);
        var workingDirectory = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory;
        var arguments = new[]
        {
            "--skip-download",
            "--dump-single-json",
            "--no-playlist",
            "--no-warnings",
            "--no-progress",
            "--encoding",
            "utf-8",
            "--",
            videoUrl
        };

        var result = await processRunner.RunAsync(
            new ProcessRunRequest(
                executablePath,
                arguments,
                workingDirectory,
                DefaultTimeout,
                MaxOutputCharacters: 32_000_000,
                MaxErrorCharacters: 1_000_000),
            cancellationToken).ConfigureAwait(false);

        if (result.Status == ProcessRunStatus.TimedOut)
        {
            throw new TimeoutException($"yt-dlp {operation}超时。");
        }

        if (result.ExitCode != 0)
        {
            var detail = SummarizeError(result.StandardError, result.StandardOutput);
            throw new InvalidOperationException(
                $"yt-dlp {operation}失败（退出码 {result.ExitCode?.ToString() ?? "未知"}）：{detail}");
        }

        return result.StandardOutput;
    }

    private static TimeSpan? GetPlayableTimeSpan(JsonElement element, string propertyName)
    {
        var seconds = GetFiniteDouble(element, propertyName);
        return seconds is >= 0 and <= 922337203685
            ? TimeSpan.FromSeconds(seconds.Value)
            : null;
    }

    private static DateOnly? ParsePublishedDate(JsonElement root)
    {
        foreach (var propertyName in new[] { "upload_date", "release_date" })
        {
            var rawDate = GetString(root, propertyName);
            if (string.IsNullOrWhiteSpace(rawDate))
            {
                continue;
            }

            DateOnly parsed;
            if (DateOnly.TryParseExact(
                    rawDate,
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out parsed) ||
                DateOnly.TryParse(
                    rawDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out parsed))
            {
                return parsed;
            }
        }

        if (root.TryGetProperty("timestamp", out var timestamp) &&
            timestamp.ValueKind == JsonValueKind.Number &&
            timestamp.TryGetInt64(out var unixSeconds) &&
            unixSeconds is >= -62135596800 and <= 253402300799)
        {
            return DateOnly.FromDateTime(
                DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime);
        }

        return null;
    }

    private static IReadOnlyList<YtDlpVideoChapter> ParseChapters(JsonElement root)
    {
        var result = new List<YtDlpVideoChapter>();
        if (!root.TryGetProperty("chapters", out var chapters) ||
            chapters.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var chapterElement in chapters.EnumerateArray())
        {
            if (chapterElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var startSeconds = GetFiniteDouble(chapterElement, "start_time");
            if (startSeconds is not (>= 0 and <= 922337203685))
            {
                continue;
            }

            var title = GetString(chapterElement, "title");
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "未命名章节";
            }

            var endSeconds = GetFiniteDouble(chapterElement, "end_time");
            TimeSpan? endTime = endSeconds is >= 0 and <= 922337203685 &&
                                endSeconds.Value >= startSeconds.Value
                ? TimeSpan.FromSeconds(endSeconds.Value)
                : null;
            result.Add(new YtDlpVideoChapter(
                title,
                TimeSpan.FromSeconds(startSeconds.Value),
                endTime));
        }

        return result
            .OrderBy(chapter => chapter.StartTime)
            .ToList();
    }

    public static string NormalizeVideoCodec(string codec)
    {
        var token = codec.Trim().Split('.')[0].ToLowerInvariant();
        return token switch
        {
            "vp9" or "vp09" => "vp9",
            "av01" or "av1" => "av01",
            "avc1" or "avc" or "h264" => "avc1",
            "hev1" or "hvc1" or "hevc" => "hevc",
            _ => token
        };
    }

    public static string NormalizeAudioCodec(string codec)
    {
        var token = codec.Trim().Split('.')[0].ToLowerInvariant();
        return token switch
        {
            "mp4a" or "aac" => "mp4a",
            "opus" => "opus",
            "vorbis" => "vorbis",
            _ => token
        };
    }

    private static bool IsNoneCodec(string? codec) =>
        string.IsNullOrWhiteSpace(codec) || codec.Equals("none", StringComparison.OrdinalIgnoreCase);

    public static bool IsSafeFormatId(string? formatId) =>
        !string.IsNullOrWhiteSpace(formatId) &&
        formatId.Length <= 64 &&
        formatId.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.');

    private static bool IsDirectProtocol(string protocol) =>
        protocol.Equals("http", StringComparison.OrdinalIgnoreCase) ||
        protocol.Equals("https", StringComparison.OrdinalIgnoreCase);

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

    private static (long? Bytes, bool IsApproximate) GetFileSize(JsonElement element)
    {
        var exact = GetFiniteDouble(element, "filesize");
        if (exact is > 0 and <= long.MaxValue)
        {
            return ((long)Math.Round(exact.Value), false);
        }

        var approximate = GetFiniteDouble(element, "filesize_approx");
        if (approximate is > 0 and <= long.MaxValue)
        {
            return ((long)Math.Round(approximate.Value), true);
        }

        return (null, false);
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
