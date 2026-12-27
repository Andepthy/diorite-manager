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
    public const string OutputTemplate = "%(id)s/%(title)s.%(ext)s";
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(6);

    public async Task<YtDlpDownloadResult> DownloadAsync(
        YtDlpDownloadRequest request,
        Action<YtDlpDownloadProgress>? onProgress = null,
        Action<ProcessOutputLine>? onOutputLine = null,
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

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new InvalidOperationException("视频缺少标题，无法下载。");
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
                var text = StripTerminalControlSequences(line.Text);
                onOutputLine?.Invoke(line with { Text = text });
                if (onProgress is not null && TryParseProgress(text, out var progress))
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

        var inspection = DownloadOutputInspector.Inspect(
            request.OutputDirectory,
            request.Title,
            request.ExternalId);
        var missingOutputs = GetMissingOutputs(request.Options, inspection);
        if (missingOutputs.Count > 0)
        {
            return new YtDlpDownloadResult(
                false,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                $"yt-dlp 已退出，但缺少预期输出：{string.Join("、", missingOutputs)}。",
                inspection.CompletedFiles.Count);
        }

        return new YtDlpDownloadResult(
            true,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.Duration,
            null,
            inspection.CompletedFiles.Count);
    }

    public static IReadOnlyList<string> BuildArguments(YtDlpDownloadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Options);
        var options = request.Options;

        // Keep yt-dlp's carriage-return progress updates. --newline would turn
        // every refresh into a complete line and flood the persisted job logs.
        var arguments = new List<string>
        {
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
            if (options.KeepIntermediateFiles)
            {
                // Keep the split video/audio streams produced before ffmpeg merges them.
                arguments.Add("-k");
            }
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
        return TryBuildExplicitFormatSelector(options)
            ?? throw new InvalidOperationException("下载视频前必须从实时探测结果中选择可用的视频流 / 音频流格式。");
    }

    /// <summary>
    /// Builds the exact yt-dlp format selector from ids chosen in the live format probe.
    /// </summary>
    public static string? TryBuildExplicitFormatSelector(DownloadJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.DownloadVideo)
        {
            return null;
        }

        var parts = new List<string>();
        if (options.IncludeVideoStream)
        {
            if (!YtDlpAdapter.IsSafeFormatId(options.VideoFormatId))
            {
                return null;
            }

            parts.Add(options.VideoFormatId!);
        }

        if (options.IncludeAudioStream)
        {
            if (!YtDlpAdapter.IsSafeFormatId(options.AudioFormatId))
            {
                return null;
            }

            parts.Add(options.AudioFormatId!);
        }

        return parts.Count == 0 ? null : string.Join('+', parts);
    }

    public static bool TryParseProgress(string line, out YtDlpDownloadProgress progress)
    {
        progress = new YtDlpDownloadProgress(0, null);
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var normalized = StripTerminalControlSequences(line);
        var percentMatch = DownloadPercentRegex().Match(normalized.Trim());
        if (!percentMatch.Success ||
            !double.TryParse(percentMatch.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) ||
            double.IsNaN(percent) || double.IsInfinity(percent))
        {
            return false;
        }

        string? etaText = null;
        var etaMatch = EtaRegex().Match(normalized);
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

    private static IReadOnlyList<string> GetMissingOutputs(
        DownloadJobOptions options,
        DownloadOutputInspection inspection)
    {
        var missing = new List<string>();
        if (options.DownloadVideo && inspection.MediaFileCount == 0)
        {
            missing.Add("视频/音频文件");
        }

        if (options.DownloadThumbnail && inspection.ThumbnailFileCount == 0)
        {
            missing.Add("缩略图");
        }

        if (options.DownloadDescription && inspection.DescriptionFileCount == 0)
        {
            missing.Add("说明文件");
        }

        return missing;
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

    private static string StripTerminalControlSequences(string text) =>
        string.IsNullOrEmpty(text) ? text : AnsiCsiRegex().Replace(text, string.Empty);

    [GeneratedRegex(@"^\[download\]\s+(\d+(?:\.\d+)?)%\s+of\b")]
    private static partial Regex DownloadPercentRegex();

    [GeneratedRegex(@"\bETA\s+([0-9]{1,2}(?::[0-9]{2}){1,2}|Unknown)", RegexOptions.IgnoreCase)]
    private static partial Regex EtaRegex();

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiCsiRegex();
}
