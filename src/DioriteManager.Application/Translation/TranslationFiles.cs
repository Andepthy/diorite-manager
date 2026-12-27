using System.Diagnostics;

namespace DioriteManager.Application.Translation;

public static class TranslationFiles
{
    public static string GetChineseSubtitlePath(string? subtitleDirectory, string? code)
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

        return Path.Combine(Path.GetFullPath(subtitleDirectory), $"{normalizedCode}-zh.srt");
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
            Debug.WriteLine($"Unable to clean translation staging directory {directory}: {exception.Message}");
        }
    }

    private static string GetStagingDirectory(Guid jobId) =>
        Path.Combine(Path.GetTempPath(), "DioriteManager", "translation", jobId.ToString("N"));
}
