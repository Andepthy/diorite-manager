using System.Globalization;
using System.Text.RegularExpressions;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
using DioriteManager.Core.Jobs;
using DioriteManager.Infrastructure.Tools;

namespace DioriteManager.Infrastructure.Downloads;

/// <summary>
/// Builds the yt-dlp argument list for download tasks and converts its progress
/// lines into application progress events. Uses the shared ProcessRunner only.
/// </summary>
public sealed partial class YtDlpDownloader(IProcessRunner processRunner) : IYtDlpDownloader
{
    public const string OutputTemplate = "%(title)s [%(id)s].%(ext)s";
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(6);

    public async Task<YtDlpDownloadResult> DownloadAsync(
        YtDlpDownloadRequest request,
        Action<YtDlpDownloadProgress>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);

        if (!Uri.TryCreate(request.VideoUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("视频 URL 必须是有效的 http 或 https 地址。");
        }

        if (string.IsNullOrWhiteSpace(request.ExternalId))
        {
            throw new InvalidOperationException("视频缺少外部标识，无法下载。");
        }

        if (!Path.IsPathFullyQualified(request.OutputDirectory))
        {
            throw new InvalidOperationException("下载工作文件夹必须是绝对路径。");
        }

        var executablePath = YtDlpAdapter.ResolveExecutable(request.ConfiguredYtDlpPath);
        Directory.CreateDirectory(request.OutputDirectory);

        var arguments = BuildArguments(request);
        var result = await processRunner.RunAsync(
            new ProcessRunRequest(
                executablePath,
                arguments,
                request.OutputDirectory,
                DownloadTimeout,
                MaxOutputCharacters: 2_000_000,
                MaxErrorCharacters: 1_000_000),
            line =>
            {
                if (onProgress is not null && TryParseProgress(line.Text, out var progress))
                {
                    onProgress(progress);
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (result.Status == ProcessRunStatus.TimedOut)
        {
            return new YtDlpDownloadResult(
                false,
                null,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                "yt-dlp 下载超时。",
                0);
        }

        if (result.ExitCode != 0)
        {
            var detail = SummarizeError(result.StandardError, result.StandardOutput);
            return new YtDlpDownloadResult(
                false,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                $"yt-dlp 下载失败（退出码 {result.ExitCode?.ToString() ?? "未知"}）：{detail}",
                0);
        }

        var outputs = FindOutputFiles(request.OutputDirectory, request.ExternalId);
        if (outputs.Count == 0)
        {
            return new YtDlpDownloadResult(
                false,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                "yt-dlp 已退出，但未在工作文件夹中找到此次任务的输出文件。",
                0);
        }

        return new YtDlpDownloadResult(
            true,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.Duration,
            null,
            outputs.Count);
    }

    public static IReadOnlyList<string> BuildArguments(YtDlpDownloadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);
        var options = request.Options;

        var arguments = new List<string>
        {
            "--newline",
            "--no-warnings",
            "--no-color",
            "--progress",
            "--windows-filenames",
            "--no-playlist",
            "--encoding",
            "utf-8",
            "-o",
            OutputTemplate
        };

        if (options.DownloadVideo)
        {
            arguments.Add("-f");
            arguments.Add(BuildFormatSelector(options));
        }
        else
        {
            arguments.Add("--skip-download");
        }

        if (options.DownloadThumbnail)
        {
            arguments.Add("--write-thumbnail");
            arguments.Add("--convert-thumbnails");
            arguments.Add("png");
        }

        if (options.DownloadDescription)
        {
            arguments.Add("--write-description");
        }

        arguments.Add("--");
        arguments.Add(request.VideoUrl);
        return arguments;
    }

    public static string BuildFormatSelector(DownloadJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var videoCodec = options.VideoCodec switch
        {
            DownloadVideoCodec.Vp9 => "vp9",
            DownloadVideoCodec.Avc1 => "avc1",
            _ => "av01"
        };
        var audioCodec = options.AudioCodec == DownloadAudioCodec.Mp4a ? "mp4a" : "opus";
        var height = options.VideoQuality switch
        {
            DownloadVideoQuality.QuadHd1440p60 => 1440,
            DownloadVideoQuality.UltraHd2160p60 => 2160,
            _ => 1080
        };
        var audioBitrateLimit = options.AudioQuality == DownloadAudioQuality.Low ? 64 : 128;

        var videoBest = $"bestvideo[vcodec^={videoCodec}][height<={height}][fps>=50]";
        var videoFallback = $"bestvideo[vcodec^={videoCodec}][height<={height}]";
        var audioBest = $"bestaudio[acodec^={audioCodec}][abr<={audioBitrateLimit}]";
        var audioFallback = $"bestaudio[acodec^={audioCodec}]";

        if (options.IncludeVideoStream && options.IncludeAudioStream)
        {
            return $"{videoBest}+{audioBest}/{videoBest}+{audioFallback}/" +
                   $"{videoFallback}+{audioBest}/{videoFallback}+{audioFallback}/" +
                   $"best[height<={height}]/best";
        }

        if (options.IncludeVideoStream)
        {
            return $"{videoBest}/{videoFallback}/best[height<={height}]";
        }

        if (options.IncludeAudioStream)
        {
            return $"{audioBest}/{audioFallback}/bestaudio";
        }

        throw new InvalidOperationException("下载视频时至少需要选择视频流或音频流。");
    }

    public static bool TryParseProgress(string line, out YtDlpDownloadProgress progress)
    {
        progress = new YtDlpDownloadProgress(0, null);
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var percentMatch = DownloadPercentRegex().Match(line.Trim());
        if (!percentMatch.Success ||
            !double.TryParse(percentMatch.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
            double.IsNaN(percent) || double.IsInfinity(percent))
        {
            return false;
        }

        string? etaText = null;
        var etaMatch = EtaRegex().Match(line);
        if (etaMatch.Success)
        {
            var raw = etaMatch.Groups[1].Value;
            if (!raw.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                var parts = raw.Split(':');
                if (parts.Length > 1 && int.TryParse(parts[0], out var first))
                {
                    parts[0] = first.ToString(CultureInfo.InvariantCulture);
                    raw = string.Join(':', parts);
                }

                etaText = raw;
            }
        }

        progress = new YtDlpDownloadProgress(Math.Clamp(percent, 0, 100), etaText);
        return true;
    }

    private static IReadOnlyList<string> FindOutputFiles(string directory, string externalId)
    {
        var suffix = $" [{externalId}]";
        var results = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.EndsWith(suffix, StringComparison.Ordinal))
            {
                results.Add(file);
            }
        }

        return results;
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

    [GeneratedRegex(@"^\[download\]\s+(\d+(?:\.\d+)?)%\s+of\b")]
    private static partial Regex DownloadPercentRegex();

    [GeneratedRegex(@"\bETA\s+([0-9]{1,2}(?::[0-9]{2}){1,2}|Unknown)", RegexOptions.IgnoreCase)]
    private static partial Regex EtaRegex();
}
