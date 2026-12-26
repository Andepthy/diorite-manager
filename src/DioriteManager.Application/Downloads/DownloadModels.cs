using DioriteManager.Core.Jobs;
using DioriteManager.Application.Processes;

namespace DioriteManager.Application.Downloads;

public sealed record YtDlpDownloadRequest(
    string VideoUrl,
    string ExternalId,
    string Title,
    string OutputDirectory,
    DownloadJobOptions Options,
    string? ConfiguredYtDlpPath);

public sealed record YtDlpDownloadProgress(double Percent, string? EtaText);

public sealed record YtDlpDownloadResult(
    bool IsSuccess,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    string? ErrorMessage,
    int OutputFileCount);

public interface IYtDlpDownloader
{
    Task<YtDlpDownloadResult> DownloadAsync(
        YtDlpDownloadRequest request,
        Action<YtDlpDownloadProgress>? onProgress = null,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}
