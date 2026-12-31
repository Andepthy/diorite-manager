using DioriteManager.Core.Jobs;

namespace DioriteManager.Core.Abstractions;

public interface IJobRepository
{
    Task<bool> HasActiveJobAsync(Guid playlistItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts a queued task and moves its playlist item to the queued state in one
    /// short transaction. Returns false if the target item does not exist.
    /// </summary>
    Task<bool> AddAsync(
        DownloadJob job,
        IReadOnlyList<JobStep> initialSteps,
        CancellationToken cancellationToken = default);

    Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a finished job and its steps from task history. Active jobs are rejected.
    /// This repository operation changes database rows only; the application service
    /// coordinates deleting the associated log files before calling it.
    /// </summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<DownloadJobContext?> GetContextAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PlaylistItemContext?> GetItemContextAsync(
        Guid playlistItemId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJob>> GetQueuedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJob>> GetRecentAsync(int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJobSummary>> GetRecentSummariesAsync(
        int take,
        CancellationToken cancellationToken = default);

    Task<int> GetMaxAttemptNumberAsync(Guid playlistItemId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJob>> GetInterruptedPendingRecoveryAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves state and result fields and mirrors the high-level status to the related
    /// playlist item. Progress and ETA are cleared when the job stops running.
    /// </summary>
    Task<bool> UpdateAsync(
        DownloadJob job,
        IReadOnlyList<JobStep>? steps = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobStep>> GetStepsAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobStepSummary>> GetStepSummariesAsync(
        IReadOnlyCollection<Guid> jobIds,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateProgressAsync(
        Guid jobId,
        double progressPercent,
        string? etaText,
        DateTimeOffset updatedAtUtc,
        double? videoProgressPercent = null,
        double? audioProgressPercent = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks tasks left Running / CancelRequested by a previous process as Interrupted.
    /// Queued tasks are intentionally left for the scheduler to pick up again.
    /// </summary>
    Task<int> MarkInterruptedAsync(DateTimeOffset timestampUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the lightweight output check note for an interrupted task without
    /// changing the related item status or success state.
    /// </summary>
    Task SetRecoveryNoteAsync(
        Guid jobId,
        string errorSummary,
        CancellationToken cancellationToken = default);
}
