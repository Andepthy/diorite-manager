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
/// current output template <c>%(title)s.%(ext)s</c>.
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
}

/// <summary>
/// Lightweight output discovery shared by successful downloads, local file lookups and
/// startup recovery. Finding a file is never treated as proof that a download completed
/// successfully. New downloads use the title-only output template; files named with the
/// legacy <c>Title [videoId]</c> pattern remain discoverable when no new-style file exists.
/// </summary>
public static class DownloadOutputInspector
{
    public static DownloadOutputInspection Inspect(string directory, string title, string? externalId = null)
    {
        if (string.IsNullOrWhiteSpace(title) || !Directory.Exists(directory))
        {
            return new DownloadOutputInspection([], []);
        }

        var sanitizedTitle = DownloadFileNaming.SanitizeYtDlpTitle(title);
        if (sanitizedTitle.Length == 0)
        {
            return new DownloadOutputInspection([], []);
        }

        var legacyStem = string.IsNullOrWhiteSpace(externalId)
            ? null
            : $"{sanitizedTitle} [{externalId.Trim()}]";
        var primaryCompleted = new List<string>();
        var primaryPartial = new List<string>();
        var legacyCompleted = new List<string>();
        var legacyPartial = new List<string>();

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            {
                var partialStem = Path.GetFileNameWithoutExtension(name);
                if (partialStem.StartsWith(sanitizedTitle + ".", StringComparison.Ordinal))
                {
                    primaryPartial.Add(file);
                }
                else if (legacyStem is not null &&
                         partialStem.StartsWith(legacyStem + ".", StringComparison.Ordinal))
                {
                    legacyPartial.Add(file);
                }

                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Equals(sanitizedTitle, StringComparison.Ordinal))
            {
                primaryCompleted.Add(file);
            }
            else if (legacyStem is not null && stem.Equals(legacyStem, StringComparison.Ordinal))
            {
                legacyCompleted.Add(file);
            }
        }

        // Prefer the current title-only filenames. Fall back to legacy id-tagged files so
        // downloads made before the naming change stay openable and transcribable.
        return primaryCompleted.Count > 0 || primaryPartial.Count > 0
            ? new DownloadOutputInspection(primaryCompleted, primaryPartial)
            : new DownloadOutputInspection(legacyCompleted, legacyPartial);
    }
}
