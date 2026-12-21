namespace DioriteManager.Application.Jobs;

/// <summary>
/// Writes the complete per-job run log. The database stores only its path.
/// </summary>
public interface IJobLogWriter
{
    string GetLogPath(Guid jobId);

    Task AppendAsync(string logPath, string content, CancellationToken cancellationToken = default);
}
