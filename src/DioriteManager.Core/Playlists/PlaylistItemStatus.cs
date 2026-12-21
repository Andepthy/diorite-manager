namespace DioriteManager.Core.Playlists;

/// <summary>
/// High-level workflow status displayed for a video inside a playlist.
/// </summary>
public enum PlaylistItemStatus
{
    NotDownloaded = 0,
    Queued = 1,
    Downloading = 2,
    Transcribing = 3,
    Translating = 4,
    Completed = 5,
    Failed = 6,
    Cancelled = 7,
    Interrupted = 8
}
