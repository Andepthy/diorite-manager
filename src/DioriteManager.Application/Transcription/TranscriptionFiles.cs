using System.Diagnostics;
using DioriteManager.Application.Downloads;

namespace DioriteManager.Application.Transcription;

public static class TranscriptionFiles
{
    private static readonly HashSet<string> SupportedMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".webm", ".mov", ".m4v", ".avi",
        ".mp3", ".m4a", ".opus", ".aac", ".flac", ".wav", ".ogg"
    };

    public static string? FindSourceVideo(string? workingDirectory, string? title, string? externalId)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            throw new InvalidOperationException("请先在“编辑播放列表”中配置工作文件夹。");
        }

        if (!Path.IsPathFullyQualified(workingDirectory))
        {
            throw new InvalidOperationException("播放列表的工作文件夹必须是绝对路径。");
        }

        if (string.IsNullOrWhiteSpace(title) ||
            string.IsNullOrWhiteSpace(externalId) ||
            !Directory.Exists(workingDirectory))
        {
            return null;
        }

        var inspection = DownloadOutputInspector.Inspect(workingDirectory, title, externalId);
        return inspection.CompletedFiles
            .Where(path => SupportedMediaExtensions.Contains(Path.GetExtension(path)))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public static string GetEnglishSubtitlePath(string? subtitleDirectory, string? code)
    {
        if (string.IsNullOrWhiteSpace(subtitleDirectory))
        {
            throw new InvalidOperationException("请先在“编辑播放列表”中配置字幕文件夹。");
        }

        if (!Path.IsPathFullyQualified(subtitleDirectory))
        {
            throw new InvalidOperationException("播放列表的字幕文件夹必须是绝对路径。");
        }

        var normalizedCode = code?.Trim() ?? string.Empty;
        if (normalizedCode.Length is 0 or > 2 ||
            normalizedCode.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException("该视频没有可用于字幕文件名的代码。");
        }

        return Path.Combine(Path.GetFullPath(subtitleDirectory), $"{normalizedCode}.srt");
    }

    public static string CreateStagingDirectory(Guid jobId)
    {
        var directory = GetStagingDirectory(jobId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
        return directory;
    }

    public static void TryDeleteStagingDirectory(Guid jobId)
    {
        var directory = GetStagingDirectory(jobId);
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Unable to clean transcription staging directory {directory}: {exception.Message}");
        }
    }

    private static string GetStagingDirectory(Guid jobId) =>
        Path.Combine(Path.GetTempPath(), "DioriteManager", "transcription", jobId.ToString("N"));
}
