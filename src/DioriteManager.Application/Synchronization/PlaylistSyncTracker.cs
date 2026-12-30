namespace DioriteManager.Application.Synchronization;

/// <summary>
/// Tracks in-flight playlist sync operations independently per playlist so switching
/// playlists never inherits another playlist's busy state or cancellation.
/// </summary>
public sealed class PlaylistSyncTracker : IDisposable
{
    private readonly Dictionary<Guid, CancellationTokenSource> _operations = [];

    public bool IsSyncing(Guid playlistId) => _operations.ContainsKey(playlistId);

    /// <summary>
    /// Starts a sync for the playlist unless one is already running. Each playlist can
    /// have at most one active sync while different playlists run concurrently.
    /// </summary>
    public bool TryStart(Guid playlistId, out CancellationToken cancellationToken)
    {
        if (_operations.ContainsKey(playlistId))
        {
            cancellationToken = default;
            return false;
        }

        var cancellation = new CancellationTokenSource();
        _operations[playlistId] = cancellation;
        cancellationToken = cancellation.Token;
        return true;
    }

    /// <summary>
    /// Cancels the sync for the given playlist without affecting other playlists.
    /// </summary>
    public void Cancel(Guid playlistId)
    {
        if (_operations.TryGetValue(playlistId, out var cancellation))
        {
            cancellation.Cancel();
        }
    }

    /// <summary>
    /// Removes the operation after it has finished (success, failure or cancellation)
    /// and releases its cancellation source.
    /// </summary>
    public void Complete(Guid playlistId)
    {
        if (_operations.Remove(playlistId, out var cancellation))
        {
            cancellation.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var cancellation in _operations.Values)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        _operations.Clear();
    }
}
