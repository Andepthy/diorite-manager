using DioriteManager.Application.Synchronization;

namespace DioriteManager.Application.Tests;

public sealed class PlaylistSyncTrackerTests
{
    [Fact]
    public void TryStart_DifferentPlaylists_RunIndependently()
    {
        using var tracker = new PlaylistSyncTracker();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        Assert.True(tracker.TryStart(first, out var firstToken));
        Assert.True(tracker.TryStart(second, out var secondToken));

        Assert.True(tracker.IsSyncing(first));
        Assert.True(tracker.IsSyncing(second));

        tracker.Cancel(first);

        Assert.True(firstToken.IsCancellationRequested);
        Assert.False(secondToken.IsCancellationRequested);
        Assert.True(tracker.IsSyncing(second));

        tracker.Complete(first);

        Assert.False(tracker.IsSyncing(first));
        Assert.True(tracker.IsSyncing(second));
        Assert.False(secondToken.IsCancellationRequested);
    }

    [Fact]
    public void TryStart_SamePlaylistTwice_IsRejectedWithoutCancellingFirstRun()
    {
        using var tracker = new PlaylistSyncTracker();
        var playlist = Guid.NewGuid();

        Assert.True(tracker.TryStart(playlist, out var firstToken));
        Assert.False(tracker.TryStart(playlist, out var secondToken));

        Assert.Equal(default, secondToken);
        Assert.False(firstToken.IsCancellationRequested);
        Assert.True(tracker.IsSyncing(playlist));
    }

    [Fact]
    public void Complete_AllowsRestartWithFreshToken()
    {
        using var tracker = new PlaylistSyncTracker();
        var playlist = Guid.NewGuid();

        Assert.True(tracker.TryStart(playlist, out var firstToken));
        tracker.Complete(playlist);
        Assert.False(tracker.IsSyncing(playlist));

        Assert.True(tracker.TryStart(playlist, out var secondToken));
        Assert.NotEqual(firstToken, secondToken);
        Assert.False(secondToken.IsCancellationRequested);
    }

    [Fact]
    public void Cancel_UnknownPlaylist_DoesNothing()
    {
        using var tracker = new PlaylistSyncTracker();

        var exception = Record.Exception(() => tracker.Cancel(Guid.NewGuid()));

        Assert.Null(exception);
    }

    [Fact]
    public void Dispose_CancelsAndClearsRunningOperations()
    {
        var tracker = new PlaylistSyncTracker();
        var playlist = Guid.NewGuid();
        Assert.True(tracker.TryStart(playlist, out var token));

        tracker.Dispose();

        Assert.True(token.IsCancellationRequested);
        Assert.False(tracker.IsSyncing(playlist));
    }
}
