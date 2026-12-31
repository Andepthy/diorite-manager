using DioriteManager.Core.Playlists;

namespace DioriteManager.Application.Playlists;

public sealed record PlaylistInput(
    string Name,
    string? WorkingDirectory = null,
    string? SubtitleDirectory = null,
    string? SourceUrl = null,
    string? DescriptionTemplate = null,
    string? TranslationPromptTemplate = null);

public sealed record PlaylistVideoItemDto(
    Guid ItemId,
    Guid VideoId,
    string Code,
    string Title,
    TimeSpan? Duration,
    PlaylistItemStatus Status,
    string? EtaText,
    int Position,
    bool IsCodeCustom = false,
    string? CustomPlaceholder = null,
    double? DownloadProgressPercent = null,
    string? Url = null,
    string? Description = null,
    DateOnly? PublishedDate = null,
    IReadOnlyList<PlaylistVideoChapterDto>? Chapters = null,
    DateTimeOffset? DetailsUpdatedAtUtc = null,
    string? ExternalId = null,
    double? VideoProgressPercent = null,
    double? AudioProgressPercent = null);

public sealed record PlaylistVideoChapterDto(
    string Title,
    TimeSpan StartTime,
    TimeSpan? EndTime);

public sealed record PlaylistDetailDto(
    Guid Id,
    string Name,
    string? WorkingDirectory,
    string? SubtitleDirectory,
    string? SourceUrl,
    string? DescriptionTemplate,
    string? TranslationPromptTemplate,
    string? ThumbnailPath,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? LastSyncedAtUtc,
    IReadOnlyList<PlaylistVideoItemDto> Items);

public sealed record PlaylistOperationResult<T>(
    bool IsSuccess,
    T? Value,
    string? ErrorMessage,
    IReadOnlyDictionary<string, string> FieldErrors)
{
    public static PlaylistOperationResult<T> Success(T value) =>
        new(true, value, null, new Dictionary<string, string>());

    public static PlaylistOperationResult<T> ValidationFailure(IReadOnlyDictionary<string, string> fieldErrors) =>
        new(false, default, fieldErrors.Values.FirstOrDefault() ?? "输入验证未通过。", fieldErrors);

    public static PlaylistOperationResult<T> Failure(string errorMessage) =>
        new(false, default, errorMessage, new Dictionary<string, string>());
}
