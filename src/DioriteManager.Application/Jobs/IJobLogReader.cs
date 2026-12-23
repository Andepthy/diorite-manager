namespace DioriteManager.Application.Jobs;

public sealed record JobLogReadResult(
    bool IsSuccess,
    bool IsMissing,
    string Text,
    bool IsTruncated,
    string? ErrorMessage);

/// <summary>
/// Reads a bounded tail from a task or step log without taking an exclusive lock on
/// the file, so an active worker can keep appending while the viewer refreshes.
/// </summary>
public interface IJobLogReader
{
    Task<JobLogReadResult> ReadTailAsync(
        string logPath,
        int maxCharacters = 200_000,
        CancellationToken cancellationToken = default);
}
