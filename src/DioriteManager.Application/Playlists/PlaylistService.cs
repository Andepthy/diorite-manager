using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;

namespace DioriteManager.Application.Playlists;

/// <summary>
/// Default implementation of <see cref="IPlaylistService"/>.
/// </summary>
public sealed class PlaylistService : IPlaylistService
{
    public const string NameField = "Name";
    public const string WorkingDirectoryField = "WorkingDirectory";
    public const string SubtitleDirectoryField = "SubtitleDirectory";
    public const string SourceUrlField = "SourceUrl";
    public const string DescriptionTemplateField = "DescriptionTemplate";
    public const string TranslationPromptTemplateField = "TranslationPromptTemplate";

    private readonly IPlaylistRepository _repository;
    private readonly TimeProvider _timeProvider;

    public PlaylistService(IPlaylistRepository repository, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<IReadOnlyList<PlaylistSummary>> GetPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        return _repository.GetSummariesAsync(cancellationToken);
    }

    public async Task<PlaylistDetailDto?> GetPlaylistDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var playlist = await _repository.GetByIdWithItemsAsync(id, cancellationToken).ConfigureAwait(false);
        return playlist is null ? null : MapToDetail(playlist);
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> CreatePlaylistAsync(
        PlaylistInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var errors = ValidateInput(input);
        if (errors.Count > 0)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        var normalizedName = input.Name.Trim();
        if (await _repository.ExistsByNameAsync(normalizedName, null, cancellationToken).ConfigureAwait(false))
        {
            errors[NameField] = $"已存在名为“{normalizedName}”的播放列表。";
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        var now = _timeProvider.GetUtcNow();
        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            WorkingDirectory = PlaylistValidation.NormalizeOptional(input.WorkingDirectory),
            SubtitleDirectory = PlaylistValidation.NormalizeOptional(input.SubtitleDirectory),
            SourceUrl = PlaylistValidation.NormalizeOptional(input.SourceUrl),
            DescriptionTemplate = string.IsNullOrWhiteSpace(input.DescriptionTemplate) ? null : input.DescriptionTemplate,
            TranslationPromptTemplate = string.IsNullOrWhiteSpace(input.TranslationPromptTemplate) ? null : input.TranslationPromptTemplate,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await _repository.AddAsync(playlist, cancellationToken).ConfigureAwait(false);
        return PlaylistOperationResult<PlaylistDetailDto>.Success(MapToDetail(playlist));
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> UpdatePlaylistAsync(
        Guid id,
        PlaylistInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var errors = ValidateInput(input);
        if (errors.Count > 0)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        var existing = await _repository.GetByIdWithItemsAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("未找到要编辑的播放列表。");
        }

        var normalizedName = input.Name.Trim();
        if (await _repository.ExistsByNameAsync(normalizedName, id, cancellationToken).ConfigureAwait(false))
        {
            errors[NameField] = $"已存在名为“{normalizedName}”的播放列表。";
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        existing.Name = normalizedName;
        existing.WorkingDirectory = PlaylistValidation.NormalizeOptional(input.WorkingDirectory);
        existing.SubtitleDirectory = PlaylistValidation.NormalizeOptional(input.SubtitleDirectory);
        existing.SourceUrl = PlaylistValidation.NormalizeOptional(input.SourceUrl);
        existing.DescriptionTemplate = string.IsNullOrWhiteSpace(input.DescriptionTemplate) ? null : input.DescriptionTemplate;
        existing.TranslationPromptTemplate = string.IsNullOrWhiteSpace(input.TranslationPromptTemplate) ? null : input.TranslationPromptTemplate;
        existing.UpdatedAtUtc = _timeProvider.GetUtcNow();

        await _repository.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
        return PlaylistOperationResult<PlaylistDetailDto>.Success(MapToDetail(existing));
    }

    public async Task<PlaylistOperationResult<bool>> DeletePlaylistAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var deleted = await _repository.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return deleted
            ? PlaylistOperationResult<bool>.Success(true)
            : PlaylistOperationResult<bool>.Failure("未找到要删除的播放列表。");
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> UpdateVideoMetadataAsync(
        Guid playlistId,
        Guid itemId,
        string? customCode,
        string? customPlaceholder,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string>();
        var normalizedCode = PlaylistCodePolicy.NormalizeCustomCode(customCode);
        if (PlaylistCodePolicy.ValidateCustomCode(normalizedCode) is { } codeError)
        {
            errors["CustomCode"] = codeError;
        }

        var normalizedPlaceholder = string.IsNullOrWhiteSpace(customPlaceholder) ? null : customPlaceholder.Trim();
        if (normalizedPlaceholder is { Length: > 256 })
        {
            errors["CustomPlaceholder"] = "{custom} 占位符不能超过 256 个字符。";
        }

        if (errors.Count > 0)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        var playlist = await _repository.GetByIdWithItemsAsync(playlistId, cancellationToken).ConfigureAwait(false);
        var item = playlist?.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        if (playlist is null || item is null)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("未找到要编辑的视频。");
        }

        if (normalizedCode is not null && playlist.Items.Any(candidate =>
                candidate.Id != itemId &&
                candidate.IsCodeCustom &&
                string.Equals(candidate.Code, normalizedCode, StringComparison.OrdinalIgnoreCase)))
        {
            errors["CustomCode"] = $"自定义代码“{normalizedCode}”已被其他视频使用。";
            return PlaylistOperationResult<PlaylistDetailDto>.ValidationFailure(errors);
        }

        var updated = await _repository.UpdateItemMetadataAsync(
            playlistId,
            itemId,
            normalizedCode,
            normalizedPlaceholder,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (!updated)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("保存视频元数据失败：视频不存在或自定义代码重复。");
        }

        return await ReloadDetailAsync(playlistId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> SetVideoStatusAsync(
        Guid playlistId,
        Guid itemId,
        PlaylistItemStatus status,
        CancellationToken cancellationToken = default)
    {
        if (status is not (PlaylistItemStatus.Completed or PlaylistItemStatus.NotDownloaded))
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("仅支持手动将状态设置为已完成或未下载。");
        }

        var updated = await _repository.UpdateItemStatusAsync(
            playlistId,
            itemId,
            status,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (!updated)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("无法更改状态：视频不存在，或该视频有进行中的任务。");
        }

        return await ReloadDetailAsync(playlistId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlaylistOperationResult<PlaylistDetailDto>> RemoveVideoAsync(
        Guid playlistId,
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        var removed = await _repository.RemoveItemAsync(
            playlistId,
            itemId,
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        if (!removed)
        {
            return PlaylistOperationResult<PlaylistDetailDto>.Failure("无法移除视频：视频不存在，或该视频有进行中的任务。");
        }

        return await ReloadDetailAsync(playlistId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PlaylistOperationResult<PlaylistDetailDto>> ReloadDetailAsync(
        Guid playlistId,
        CancellationToken cancellationToken)
    {
        var refreshed = await _repository.GetByIdWithItemsAsync(playlistId, cancellationToken).ConfigureAwait(false);
        return refreshed is null
            ? PlaylistOperationResult<PlaylistDetailDto>.Failure("播放列表已不存在。")
            : PlaylistOperationResult<PlaylistDetailDto>.Success(MapToDetail(refreshed));
    }

    private static Dictionary<string, string> ValidateInput(PlaylistInput input)
    {
        var errors = new Dictionary<string, string>();

        if (PlaylistValidation.ValidateName(input.Name) is { } nameError)
        {
            errors[NameField] = nameError;
        }

        if (PlaylistValidation.ValidateOptionalDirectoryPath(input.WorkingDirectory, "工作文件夹") is { } workDirError)
        {
            errors[WorkingDirectoryField] = workDirError;
        }

        if (PlaylistValidation.ValidateOptionalDirectoryPath(input.SubtitleDirectory, "字幕文件夹") is { } subDirError)
        {
            errors[SubtitleDirectoryField] = subDirError;
        }

        if (PlaylistValidation.ValidateUrl(input.SourceUrl) is { } urlError)
        {
            errors[SourceUrlField] = urlError;
        }

        if (PlaylistValidation.ValidateOptionalTemplate(input.DescriptionTemplate, "视频简介模板") is { } descError)
        {
            errors[DescriptionTemplateField] = descError;
        }

        if (PlaylistValidation.ValidateOptionalTemplate(input.TranslationPromptTemplate, "LLM 翻译提示词") is { } promptError)
        {
            errors[TranslationPromptTemplateField] = promptError;
        }

        return errors;
    }

    internal static PlaylistDetailDto MapToDetail(Playlist playlist)
    {
        var items = playlist.Items
            .OrderBy(i => i.Position)
            .Select(i =>
            {
                var chapters = i.Video?.Chapters
                    .OrderBy(chapter => chapter.Position)
                    .Select(chapter => new PlaylistVideoChapterDto(
                        chapter.Title,
                        chapter.StartTime,
                        chapter.EndTime))
                    .ToList();
                return new PlaylistVideoItemDto(
                    i.Id,
                    i.VideoId,
                    i.Code,
                    i.Video?.Title ?? "(未知标题)",
                    i.Video?.Duration,
                    i.Status,
                    i.EtaText,
                    i.Position,
                    i.IsCodeCustom,
                    i.CustomPlaceholder,
                    i.DownloadProgressPercent,
                    i.Video?.Url,
                    i.Video?.Description,
                    i.Video?.PublishedDate,
                    chapters,
                    i.Video?.DetailsUpdatedAtUtc,
                    i.Video?.ExternalId,
                    i.VideoProgressPercent,
                    i.AudioProgressPercent);
            })
            .ToList();

        return new PlaylistDetailDto(
            playlist.Id,
            playlist.Name,
            playlist.WorkingDirectory,
            playlist.SubtitleDirectory,
            playlist.SourceUrl,
            playlist.DescriptionTemplate,
            playlist.TranslationPromptTemplate,
            playlist.ThumbnailPath,
            playlist.CreatedAtUtc,
            playlist.UpdatedAtUtc,
            playlist.LastSyncedAtUtc,
            items);
    }
}
