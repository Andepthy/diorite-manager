namespace DioriteManager.Application.Jobs;

/// <summary>Result of a finished task as presented to the user outside the app.</summary>
public enum JobCompletionOutcome
{
    Completed = 0,
    CompletedWithWarning = 1,
    Failed = 2
}

/// <summary>
/// Content of a task completion notification. Carries only display data; notification
/// transport (system toast, etc.) is an outer-layer concern.
/// </summary>
public sealed record JobCompletionNotification(
    Guid JobId,
    string VideoTitle,
    string? PlaylistName,
    JobCompletionOutcome Outcome,
    IReadOnlyList<string> StepLabels,
    string? DetailMessage);

/// <summary>
/// Publishes a notification when a task reaches a terminal Completed / Failed state.
/// Implementations must handle their own failures and never throw into the job pipeline.
/// </summary>
public interface IJobCompletionNotifier
{
    void NotifyJobCompleted(JobCompletionNotification notification);
}
