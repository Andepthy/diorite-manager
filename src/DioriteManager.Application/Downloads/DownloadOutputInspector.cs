using System.Text;

namespace DioriteManager.Application.Downloads;

public sealed record DownloadOutputInspection(
    IReadOnlyList<string> CompletedFiles,
    IReadOnlyList<string> PartialFiles)
{
    public int MediaFileCount => CompletedFiles.Count(file => IsMediaFile(file));

    public int ThumbnailFileCount => CompletedFiles.Count(file => IsThumbnailFile(file));

    public int DescriptionFileCount => CompletedFiles.Count(file =>
        string.Equals(Path.GetExtension(file), ".description", StringComparison.OrdinalIgnoreCase));

    public static bool IsDescriptionFile(string file) =>
        string.Equals(Path.GetExtension(file), ".description", StringComparison.OrdinalIgnoreCase);

    public static bool IsThumbnailFile(string file)
    {
        var extension = Path.GetExtension(file);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".avif", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMediaFile(string file) => !IsDescriptionFile(file) && !IsThumbnailFile(file);
}

/// <summary>
/// Mirrors the filename rules yt-dlp applies with <c>--windows-filenames</c> and the
/// output template <c>%(id)s/%(title)s.%(ext)s</c>.
/// </summary>
public static class DownloadFileNaming
{
    public static string SanitizeYtDlpTitle(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(title.Length);
        foreach (var character in title)
        {
            switch (character)
            {
                case '\\':
                    builder.Append('⧹');
                    break;
                case '/':
                    builder.Append('⧸');
                    break;
                case '<':
                    builder.Append('＜');
                    break;
                case '>':
                    builder.Append('＞');
                    break;
                case ':':
                    builder.Append('：');
                    break;
                case '"':
                    builder.Append('＂');
                    break;
                case '|':
                    builder.Append('｜');
                    break;
                case '?':
                    builder.Append('？');
                    break;
                case '*':
                    builder.Append('＊');
                    break;
                case '\n':
                    builder.Append(' ');
                    break;
                default:
                    if (!char.IsControl(character))
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        // Windows silently removes trailing dots and spaces when creating a file name.
        return builder.ToString().TrimEnd(' ', '.');
    }

    /// <summary>
    /// Returns the per-video output directory, or null when the platform id cannot be
    /// used as a single safe directory name.
    /// </summary>
    public static string? GetVideoDirectory(string workingDirectory, string? externalId)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || string.IsNullOrWhiteSpace(externalId))
        {
            return null;
        }

        var id = externalId.Trim();
        if (id is "." or ".." ||
            id.Length > 128 ||
            id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            id.Contains('/') ||
            id.Contains('\\'))
        {
            return null;
        }

        return Path.Combine(Path.GetFullPath(workingDirectory), id);
    }
}

/// <summary>
/// Lightweight output discovery shared by successful downloads, local file lookups and
/// startup recovery. Finding a file is never treated as proof that a download completed
/// successfully. Outputs live only in <c>WorkingDirectory/{videoId}</c> and use the
/// sanitized title as their filename stem; files in the working-directory root or old
/// <c>Title [videoId]</c> files are not compatibility fallbacks.
/// </summary>
public static class DownloadOutputInspector
{
    public static DownloadOutputInspection Inspect(string directory, string title, string externalId)
    {
        var videoDirectory = DownloadFileNaming.GetVideoDirectory(directory, externalId);
        if (string.IsNullOrWhiteSpace(title) ||
            videoDirectory is null ||
            !Directory.Exists(videoDirectory))
        {
            return new DownloadOutputInspection([], []);
        }

        var sanitizedTitle = DownloadFileNaming.SanitizeYtDlpTitle(title);
        if (sanitizedTitle.Length == 0)
        {
            return new DownloadOutputInspection([], []);
        }

        var completed = new List<string>();
        var partial = new List<string>();

        foreach (var file in Directory.EnumerateFiles(videoDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            {
                var partialStem = Path.GetFileNameWithoutExtension(name);
                if (partialStem.StartsWith(sanitizedTitle + ".", StringComparison.Ordinal))
                {
                    partial.Add(file);
                }

                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Equals(sanitizedTitle, StringComparison.Ordinal))
            {
                completed.Add(file);
            }
        }

        return new DownloadOutputInspection(completed, partial);
    }
}
