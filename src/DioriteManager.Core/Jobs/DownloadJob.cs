using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Core.Jobs;

public enum DownloadJobStatus
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    CancelRequested = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6,
    Interrupted = 7
}

public enum DownloadVideoCodec
{
    Av01 = 0,
    Vp9 = 1,
    Avc1 = 2
}

public enum DownloadVideoQuality
{
    FullHd1080p60 = 0,
    QuadHd1440p60 = 1,
    UltraHd2160p60 = 2
}

public enum DownloadAudioCodec
{
    Opus = 0,
    Mp4a = 1
}

public enum DownloadAudioQuality
{
    Medium = 0,
    Low = 1
}

/// <summary>
/// Persisted options for one download task, matching the "创建任务" dialog.
/// </summary>
public sealed class DownloadJobOptions
{
    public bool DownloadVideo { get; set; } = true;

    public bool DownloadThumbnail { get; set; } = true;

    public bool DownloadDescription { get; set; } = true;

    public bool IncludeVideoStream { get; set; } = true;

    public DownloadVideoCodec VideoCodec { get; set; } = DownloadVideoCodec.Av01;

    public DownloadVideoQuality VideoQuality { get; set; } = DownloadVideoQuality.FullHd1080p60;

    public bool IncludeAudioStream { get; set; } = true;

    public DownloadAudioCodec AudioCodec { get; set; } = DownloadAudioCodec.Opus;

    public DownloadAudioQuality AudioQuality { get; set; } = DownloadAudioQuality.Medium;

    /// <summary>Exact yt-dlp video-only format id selected from a live format probe.</summary>
    public string? VideoFormatId { get; set; }

    /// <summary>Exact yt-dlp audio-only format id selected from a live format probe.</summary>
    public string? AudioFormatId { get; set; }

    /// <summary>Probed video stream size in bytes, used to weight split-stream progress.</summary>
    public long? VideoFormatSizeBytes { get; set; }

    /// <summary>Probed audio stream size in bytes, used to weight split-stream progress.</summary>
    public long? AudioFormatSizeBytes { get; set; }

    /// <summary>Keep split video/audio streams after merging (yt-dlp -k / --keep-video).</summary>
    public bool KeepIntermediateFiles { get; set; }
}

public static class DownloadJobValidation
{
    public static string? Validate(DownloadJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.DownloadVideo && !options.DownloadThumbnail && !options.DownloadDescription)
        {
            return "至少选择一项要下载的内容。";
        }

        if (options.DownloadVideo && !options.IncludeVideoStream && !options.IncludeAudioStream)
        {
            return "下载视频时至少需要选择视频流或音频流。";
        }

        return null;
    }

    public static bool HasCompleteExplicitFormats(DownloadJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.DownloadVideo)
        {
            return true;
        }

        if (options.IncludeVideoStream && !IsSafeFormatId(options.VideoFormatId))
        {
            return false;
        }

        if (options.IncludeAudioStream && !IsSafeFormatId(options.AudioFormatId))
        {
            return false;
        }

        return options.IncludeVideoStream || options.IncludeAudioStream;
    }

    public static string? ValidateForCreation(DownloadJobOptions options)
    {
        var basicError = Validate(options);
        if (basicError is not null)
        {
            return basicError;
        }

        return HasCompleteExplicitFormats(options) ? null : "请先获取并选择可用的视频流 / 音频流格式。";
    }

    public static bool IsSafeFormatId(string? formatId) =>
        !string.IsNullOrWhiteSpace(formatId) &&
        formatId.Length <= 64 &&
        formatId.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.');
}

/// <summary>
/// One row represents one user-requested task attempt; its selected stages are JobSteps.
/// </summary>
public sealed class DownloadJob
{
    public Guid Id { get; set; }

    public Guid PlaylistId { get; set; }

    public Guid PlaylistItemId { get; set; }

    public Guid VideoId { get; set; }

    public DownloadJobStatus Status { get; set; } = DownloadJobStatus.Queued;

    public DownloadJobOptions Options { get; set; } = new();

    public bool TranscriptionVadFilter { get; set; } = true;

    public bool TranscriptionUseBatched { get; set; } = true;

    public string TranscriptionModel { get; set; } = TranscriptionJobOptions.DefaultModel;

    public string TranscriptionLanguage { get; set; } = TranscriptionJobOptions.DefaultLanguage;

    public string? TranscriptionOutputPath { get; set; }

    public Guid? TranslationProfileId { get; set; }

    public string? TranslationProfileName { get; set; }

    public string? TranslationApiBase { get; set; }

    public string? TranslationModel { get; set; }

    public int? TranslationBatchSize { get; set; }

    public int? TranslationThreadCount { get; set; }

    public string? TranslationTargetLanguage { get; set; }

    public string? TranslationPrompt { get; set; }

    public bool TranslationCustomReplacementsEnabled { get; set; }

    public bool TranslationSanitizeEnabled { get; set; }

    public bool TranslationTraditionalToSimplifiedEnabled { get; set; }

    /// <summary>JSON snapshot of the global text replacement rules at task creation.</summary>
    public string? TranslationCustomReplacements { get; set; }

    public string? TranslationOutputPath { get; set; }

    public double? ProgressPercent { get; set; }

    public double? VideoProgressPercent { get; set; }

    public double? AudioProgressPercent { get; set; }

    public string? EtaText { get; set; }

    public string? ErrorSummary { get; set; }

    public string? LogPath { get; set; }

    public int? ExitCode { get; set; }

    public int AttemptNumber { get; set; } = 1;

    public Guid? RetryOfJobId { get; set; }

    public bool RecoveryChecked { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? FinishedAtUtc { get; set; }
}

public sealed record DownloadJobContext(
    DownloadJob Job,
    Playlist Playlist,
    PlaylistItem Item,
    Video Video);

public sealed record PlaylistItemContext(
    Playlist Playlist,
    PlaylistItem Item,
    Video Video);

public sealed record DownloadJobCreateResult(bool IsSuccess, Guid JobId, string? ErrorMessage)
{
    public static DownloadJobCreateResult Success(Guid jobId) => new(true, jobId, null);

    public static DownloadJobCreateResult Failure(string errorMessage) => new(false, Guid.Empty, errorMessage);
}

public sealed record DownloadJobOperationResult(bool IsSuccess, Guid JobId, int AttemptNumber, string? ErrorMessage)
{
    public static DownloadJobOperationResult Success(Guid jobId, int attemptNumber = 0) =>
        new(true, jobId, attemptNumber, null);

    public static DownloadJobOperationResult Failure(string errorMessage) =>
        new(false, Guid.Empty, 0, errorMessage);
}

public sealed record DownloadJobSummary(
    Guid Id,
    Guid PlaylistId,
    Guid PlaylistItemId,
    Guid VideoId,
    string VideoTitle,
    string PlaylistName,
    string ItemCode,
    DownloadJobStatus Status,
    int AttemptNumber,
    int? ExitCode,
    double? ProgressPercent,
    string? EtaText,
    string? ErrorSummary,
    string? LogPath,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    Guid? RetryOfJobId,
    double? VideoProgressPercent = null,
    double? AudioProgressPercent = null);
