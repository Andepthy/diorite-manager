namespace DioriteManager.Core.Videos;

/// <summary>
/// Global metadata record for a video shared across playlists.
/// </summary>
public sealed class Video
{
    public const string DefaultPlatform = "YouTube";

    public Guid Id { get; set; }

    public string Platform { get; set; } = DefaultPlatform;

    public string ExternalId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public TimeSpan? Duration { get; set; }

    public string? Url { get; set; }

    public string? ThumbnailUrl { get; set; }

    /// <summary>Original, unmodified video description returned by the metadata provider.</summary>
    public string? Description { get; set; }

    public DateOnly? PublishedDate { get; set; }

    /// <summary>When the full per-video details (description, date, chapters) were last refreshed.</summary>
    public DateTimeOffset? DetailsUpdatedAtUtc { get; set; }

    public DateTimeOffset? MetadataUpdatedAtUtc { get; set; }

    public ICollection<VideoChapter> Chapters { get; set; } = [];
}

/// <summary>
/// A chapter marker in a video's original description metadata.
/// </summary>
public sealed class VideoChapter
{
    public Guid Id { get; set; }

    public Guid VideoId { get; set; }

    public int Position { get; set; }

    public string Title { get; set; } = string.Empty;

    public TimeSpan StartTime { get; set; }

    public TimeSpan? EndTime { get; set; }
}

/// <summary>
/// Provider-neutral detail update written to a video after a successful metadata refresh.
/// </summary>
public sealed record VideoDetailsUpdate(
    string Title,
    TimeSpan? Duration,
    string? Url,
    string? Description,
    DateOnly? PublishedDate,
    IReadOnlyList<VideoChapterUpdate> Chapters);

public sealed record VideoChapterUpdate(
    string Title,
    TimeSpan StartTime,
    TimeSpan? EndTime);
