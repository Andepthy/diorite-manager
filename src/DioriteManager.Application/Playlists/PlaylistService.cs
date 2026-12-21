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

        if (PlaylistValidation.ValidateOptionalUrl(input.SourceUrl) is { } urlError)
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

    private static PlaylistDetailDto MapToDetail(Playlist playlist)
    {
        var items = playlist.Items
            .OrderBy(i => i.Position)
            .Select(i => new PlaylistVideoItemDto(
                i.Id,
                i.VideoId,
                i.Code,
                i.Video?.Title ?? "(未知标题)",
                i.Video?.Duration,
                i.Status,
                null,
                i.Position))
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
