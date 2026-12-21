using DioriteManager.Core.Jobs;

namespace DioriteManager.Core.Abstractions;

public interface IJobRepository
{
    Task<bool> HasActiveJobAsync(Guid playlistItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts a queued task and moves its playlist item to the queued state in one
    /// short transaction. Returns false if the target item does not exist.
    /// </summary>
    Task<bool> AddAsync(DownloadJob job, CancellationToken cancellationToken = default);

    Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<DownloadJobContext?> GetContextAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJob>> GetQueuedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJob>> GetRecentAsync(int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves state and result fields and mirrors the high-level status to the related
    /// playlist item. Progress and ETA are cleared when the job stops running.
    /// </summary>
    Task<bool> UpdateAsync(DownloadJob job, CancellationToken cancellationToken = default);

    Task<bool> UpdateProgressAsync(
        Guid jobId,
        double progressPercent,
        string? etaText,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks tasks left Running / CancelRequested by a previous process as Interrupted.
    /// Queued tasks are intentionally left for the scheduler to pick up again.
    /// </summary>
    Task<int> MarkInterruptedAsync(DateTimeOffset timestampUtc, CancellationToken cancellationToken = default);
}
