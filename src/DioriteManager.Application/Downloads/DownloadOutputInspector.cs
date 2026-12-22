namespace DioriteManager.Application.Downloads;

public sealed record DownloadOutputInspection(
    IReadOnlyList<string> CompletedFiles,
    IReadOnlyList<string> PartialFiles)
{
    public int MediaFileCount => CompletedFiles.Count(file => IsMediaFile(file));

    public int ThumbnailFileCount => CompletedFiles.Count(file => IsThumbnailFile(file));

    public int DescriptionFileCount => CompletedFiles.Count(file =>
        string.Equals(Path.GetExtension(file), ".description", StringComparison.OrdinalIgnoreCase));

    private static bool IsDescriptionFile(string file) =>
        string.Equals(Path.GetExtension(file), ".description", StringComparison.OrdinalIgnoreCase);

    private static bool IsThumbnailFile(string file)
    {
        var extension = Path.GetExtension(file);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".avif", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMediaFile(string file) => !IsDescriptionFile(file) && !IsThumbnailFile(file);
}

/// <summary>
/// Lightweight output discovery shared by successful downloads and startup recovery.
/// Finding a file is never treated as proof that a download completed successfully.
/// </summary>
public static class DownloadOutputInspector
{
    public static DownloadOutputInspection Inspect(string directory, string externalId)
    {
        if (string.IsNullOrWhiteSpace(externalId) || !Directory.Exists(directory))
        {
            return new DownloadOutputInspection([], []);
        }

        var suffix = $" [{externalId}]";
        var completed = new List<string>();
        var partial = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            {
                if (name.Contains(suffix + ".", StringComparison.Ordinal))
                {
                    partial.Add(file);
                }

                continue;
            }

            if (Path.GetFileNameWithoutExtension(file).EndsWith(suffix, StringComparison.Ordinal))
            {
                completed.Add(file);
            }
        }

        return new DownloadOutputInspection(completed, partial);
    }
}
