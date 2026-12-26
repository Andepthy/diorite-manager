namespace DioriteManager.Application.Downloads;

public sealed record YtDlpVideoFormat(
    string FormatId,
    string Codec,
    int? Height,
    double? Fps,
    string Container,
    double? BitrateKbps,
    long? FileSizeBytes = null,
    bool IsFileSizeApproximate = false);

public sealed record YtDlpAudioFormat(
    string FormatId,
    string Codec,
    double? BitrateKbps,
    string Container,
    double? SampleRate,
    long? FileSizeBytes = null,
    bool IsFileSizeApproximate = false);

public sealed record YtDlpFormatCatalog(
    string Title,
    IReadOnlyList<YtDlpVideoFormat> VideoFormats,
    IReadOnlyList<YtDlpAudioFormat> AudioFormats);

public interface IYtDlpFormatProbe
{
    Task<YtDlpFormatCatalog> GetVideoFormatsAsync(
        string videoUrl,
        string? configuredExecutablePath,
        CancellationToken cancellationToken = default);
}

public interface IDownloadFormatService
{
    Task<YtDlpFormatCatalog> GetAvailableFormatsAsync(
        string videoUrl,
        CancellationToken cancellationToken = default);
}
