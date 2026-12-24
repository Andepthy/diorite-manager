namespace DioriteManager.Core.Jobs;

public enum JobStepType
{
    Download = 0,
    Transcribe = 1,

    /// <summary>Reserved for the planned LLM translation stage; not executable yet.</summary>
    Translate = 2
}

public enum JobStepStatus
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    Interrupted = 5,
    SucceededWithWarning = 6,

    /// <summary>This selected step never ran because an earlier stage failed or the task was cancelled/interrupted.</summary>
    Skipped = 7
}

/// <summary>
/// One concrete operation inside a task attempt. A unified workflow stores every user-selected
/// stage up front in execution order; legacy single-stage tasks have one step.
/// </summary>
public sealed class JobStep
{
    public Guid Id { get; set; }

    public Guid JobId { get; set; }

    public JobStepType StepType { get; set; }

    public int Sequence { get; set; }

    public JobStepStatus Status { get; set; } = JobStepStatus.Queued;

    public string ToolName { get; set; } = "yt-dlp";

    public int? ExitCode { get; set; }

    public string? ErrorSummary { get; set; }

    public string? LogPath { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? FinishedAtUtc { get; set; }

    public void Begin(DateTimeOffset startedAtUtc, string logPath)
    {
        if (Status != JobStepStatus.Queued)
        {
            throw new InvalidOperationException($"只有排队中的步骤可以开始，当前状态为 {Status}。");
        }

        Status = JobStepStatus.Running;
        StartedAtUtc = startedAtUtc;
        LogPath = logPath;
        ExitCode = null;
        ErrorSummary = null;
        FinishedAtUtc = null;
    }

    public void Complete(
        JobStepStatus status,
        DateTimeOffset finishedAtUtc,
        int? exitCode,
        string? errorSummary)
    {
        if (Status is not (JobStepStatus.Queued or JobStepStatus.Running))
        {
            throw new InvalidOperationException($"步骤已经结束，当前状态为 {Status}。");
        }

        if (status is not (JobStepStatus.Succeeded or JobStepStatus.SucceededWithWarning or
            JobStepStatus.Failed or JobStepStatus.Cancelled))
        {
            throw new ArgumentOutOfRangeException(nameof(status), "步骤完成状态必须是成功、失败或已取消。");
        }

        if (status == JobStepStatus.Succeeded && exitCode != 0)
        {
            throw new InvalidOperationException("成功的步骤必须具有退出码 0。");
        }

        Status = status;
        FinishedAtUtc = finishedAtUtc;
        ExitCode = exitCode;
        ErrorSummary = errorSummary;
    }

    public void Interrupt(DateTimeOffset finishedAtUtc, string errorSummary)
    {
        if (Status is not (JobStepStatus.Queued or JobStepStatus.Running))
        {
            throw new InvalidOperationException($"只有未结束的步骤可以标记为中断，当前状态为 {Status}。");
        }

        Status = JobStepStatus.Interrupted;
        FinishedAtUtc = finishedAtUtc;
        ErrorSummary = errorSummary;
    }

    public void Skip(DateTimeOffset finishedAtUtc, string reason)
    {
        if (Status != JobStepStatus.Queued)
        {
            throw new InvalidOperationException($"只有尚未开始的步骤可以标记为未执行，当前状态为 {Status}。");
        }

        Status = JobStepStatus.Skipped;
        FinishedAtUtc = finishedAtUtc;
        ExitCode = null;
        ErrorSummary = reason;
    }
}

public sealed record JobStepSummary(
    Guid Id,
    Guid JobId,
    JobStepType StepType,
    int Sequence,
    JobStepStatus Status,
    string ToolName,
    int? ExitCode,
    string? ErrorSummary,
    string? LogPath,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc);
