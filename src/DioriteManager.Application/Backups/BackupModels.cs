using DioriteManager.Application.Data;
using DioriteManager.Application.Settings;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Application.Backups;

public sealed record BackupSelection(
    IReadOnlyList<Guid> PlaylistIds,
    bool IncludeLogs,
    bool IncludeTextReplacementRules = true);

public sealed record BackupOperationResult(
    bool IsSuccess,
    string? ErrorMessage,
    int PlaylistCount = 0,
    int LogFileCount = 0)
{
    /// <summary>
    /// Local playlists that collide with a backup playlist by id and/or name. Populated when
    /// an import stops so the user can decide whether to overwrite them.
    /// </summary>
    public IReadOnlyList<BackupPlaylistConflict> PlaylistConflicts { get; init; } = [];

    /// <summary>Number of local playlists replaced by an import that used the overwrite policy.</summary>
    public int OverwrittenPlaylistCount { get; init; }

    /// <summary>
    /// Export: replacement rules written to the backup. Import: replacement rules newly added
    /// to the local settings; source duplicates are skipped.
    /// </summary>
    public int TextReplacementRuleCount { get; init; }

    /// <summary>Import: replacement rules skipped because the local settings already contain their source.</summary>
    public int SkippedTextReplacementRuleCount { get; init; }
}

/// <summary>How an import treats local playlists that match a backup playlist by id or name.</summary>
public enum BackupPlaylistConflictPolicy
{
    /// <summary>Abort the import without changing any data.</summary>
    Abort,

    /// <summary>Replace the conflicting local playlists with the backup copies.</summary>
    Overwrite
}

public sealed record BackupImportOptions(
    BackupPlaylistConflictPolicy PlaylistConflictPolicy = BackupPlaylistConflictPolicy.Abort);

/// <summary>A backup playlist colliding with an existing local playlist by id and/or name.</summary>
public sealed record BackupPlaylistConflict(
    Guid BackupPlaylistId,
    string BackupPlaylistName,
    Guid LocalPlaylistId,
    string LocalPlaylistName,
    bool IdMatches,
    bool NameMatches);

public interface IAppBackupService
{
    Task<BackupOperationResult> ExportAsync(
        string filePath,
        BackupSelection selection,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> ImportAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> ImportAsync(
        string filePath,
        BackupImportOptions options,
        CancellationToken cancellationToken = default);
}

public sealed class BackupManifest
{
    public int FormatVersion { get; set; } = AppDataVersion.BackupFormatVersion;

    public int DataVersion { get; set; } = AppDataVersion.Current;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public bool IncludesLogs { get; set; }

    public bool IncludesTextReplacementRules { get; set; }

    public List<TextReplacementRule> TextReplacementRules { get; set; } = [];

    public List<BackupPlaylist> Playlists { get; set; } = [];
}

public sealed class BackupPlaylist
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? SourceUrl { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? SubtitleDirectory { get; set; }
    public string? DescriptionTemplate { get; set; }
    public string? TranslationPromptTemplate { get; set; }

    /// <summary>
    /// Archive entry name holding the cached playlist thumbnail, or null when the
    /// playlist had no local thumbnail at export time.
    /// </summary>
    public string? ThumbnailFile { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? LastSyncedAtUtc { get; set; }
    public List<BackupPlaylistItem> Items { get; set; } = [];
    public List<BackupJob> Jobs { get; set; } = [];
}

public sealed class BackupPlaylistItem
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public bool IsCodeCustom { get; set; }
    public string? CustomPlaceholder { get; set; }
    public int Position { get; set; }
    public PlaylistItemStatus Status { get; set; }
    public double? DownloadProgressPercent { get; set; }
    public double? VideoProgressPercent { get; set; }
    public double? AudioProgressPercent { get; set; }
    public string? EtaText { get; set; }
    public DateTimeOffset AddedAtUtc { get; set; }
    public BackupVideo Video { get; set; } = new();
}

public sealed class BackupVideo
{
    public Guid Id { get; set; }
    public string Platform { get; set; } = Video.DefaultPlatform;
    public string ExternalId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public TimeSpan? Duration { get; set; }
    public string? Url { get; set; }
    public string? ThumbnailUrl { get; set; }
    public string? Description { get; set; }
    public DateOnly? PublishedDate { get; set; }
    public DateTimeOffset? DetailsUpdatedAtUtc { get; set; }
    public DateTimeOffset? MetadataUpdatedAtUtc { get; set; }
    public List<VideoChapter> Chapters { get; set; } = [];
}

public sealed class BackupJob
{
    public DownloadJob Job { get; set; } = new();
    public List<JobStep> Steps { get; set; } = [];
}
