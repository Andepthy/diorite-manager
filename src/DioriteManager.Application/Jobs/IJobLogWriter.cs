namespace DioriteManager.Application.Jobs;

/// <summary>
/// Writes the complete per-job run log. The database stores only its path.
/// </summary>
public interface IJobLogWriter
{
    string GetLogPath(Guid jobId);

    Task AppendAsync(string logPath, string content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes all app-owned logs for one job: its task log file and the obsolete
    /// per-job log directory left by older versions. Paths are derived from the job id under the configured log
    /// root, never from a database path. Missing logs count as success (idempotent).
    /// </summary>
    Task<JobLogDeletionResult> DeleteJobLogsAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);
}

public sealed record JobLogDeletionResult(bool IsSuccess, string? ErrorMessage)
{
    public static JobLogDeletionResult Success() => new(true, null);

    public static JobLogDeletionResult Failure(string errorMessage) => new(false, errorMessage);
}
