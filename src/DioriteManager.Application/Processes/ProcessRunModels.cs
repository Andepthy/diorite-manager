namespace DioriteManager.Application.Processes;

public enum ProcessRunStatus
{
    Completed = 0,
    TimedOut = 1
}

public enum ProcessOutputChannel
{
    StandardOutput = 0,
    StandardError = 1
}

public sealed record ProcessOutputLine(
    ProcessOutputChannel Channel,
    string Text,
    bool IsCarriageReturnUpdate = false);

public sealed record ProcessRunRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    TimeSpan? Timeout = null,
    int MaxOutputCharacters = 16_000_000,
    int MaxErrorCharacters = 256_000,
    IReadOnlyDictionary<string, string>? EnvironmentVariables = null);

public sealed record ProcessRunResult(
    ProcessRunStatus Status,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    bool StandardOutputTruncated,
    bool StandardErrorTruncated);

public interface IProcessRunner
{
    /// <summary>
    /// Runs a process without a shell. Cancellation terminates the process tree and
    /// throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Same as <see cref="RunAsync(ProcessRunRequest, CancellationToken)"/> while also
    /// reporting lines from both streams as they arrive. Callbacks from stdout and stderr
    /// can run concurrently and must be thread-safe.
    /// </summary>
    Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        Action<ProcessOutputLine>? onOutputLine,
        CancellationToken cancellationToken = default);
}
