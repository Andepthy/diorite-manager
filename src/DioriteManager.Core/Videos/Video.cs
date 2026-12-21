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

    public DateTimeOffset? MetadataUpdatedAtUtc { get; set; }
}
