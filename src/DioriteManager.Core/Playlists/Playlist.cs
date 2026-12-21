using DioriteManager.Core.Videos;

namespace DioriteManager.Core.Playlists;

/// <summary>
/// Represents a user-created playlist or video workflow collection.
/// </summary>
public sealed class Playlist
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? SourceUrl { get; set; }

    public string? WorkingDirectory { get; set; }

    public string? SubtitleDirectory { get; set; }

    public string? DescriptionTemplate { get; set; }

    public string? TranslationPromptTemplate { get; set; }

    public string? ThumbnailPath { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public DateTimeOffset? LastSyncedAtUtc { get; set; }

    public ICollection<PlaylistItem> Items { get; set; } = [];
}

/// <summary>
/// Join entity linking a <see cref="Video"/> to a <see cref="Playlist"/> with display ordering.
/// </summary>
public sealed class PlaylistItem
{
    public Guid Id { get; set; }

    public Guid PlaylistId { get; set; }

    public Guid VideoId { get; set; }

    public string Code { get; set; } = string.Empty;

    public int Position { get; set; }

    public PlaylistItemStatus Status { get; set; } = PlaylistItemStatus.NotDownloaded;

    public DateTimeOffset AddedAtUtc { get; set; }

    public Playlist? Playlist { get; set; }

    public Video? Video { get; set; }
}
