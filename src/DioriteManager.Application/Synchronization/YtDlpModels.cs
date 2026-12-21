namespace DioriteManager.Application.Synchronization;

public sealed record YtDlpPlaylistEntry(
    string ExternalId,
    string Title,
    TimeSpan? Duration,
    string? Url,
    string? ThumbnailUrl);

public sealed record YtDlpPlaylistInfo(
    string? Title,
    string? ThumbnailUrl,
    IReadOnlyList<YtDlpPlaylistEntry> Entries);

public interface IYtDlpAdapter
{
    Task<YtDlpPlaylistInfo> GetPlaylistAsync(
        string sourceUrl,
        string? configuredExecutablePath,
        CancellationToken cancellationToken = default);
}
