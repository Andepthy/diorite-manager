using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Playlists;
using DioriteManager.Application.Templates;
using DioriteManager.Core.Templates;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// ViewModel backing the shared Create / Edit Playlist dialog.
/// </summary>
public sealed partial class PlaylistEditorViewModel : ObservableObject
{
    private readonly IPlaylistService _playlistService;
    private readonly IFolderPickerService _folderPickerService;
    private readonly Guid? _editingPlaylistId;

    public bool IsEditMode => _editingPlaylistId.HasValue;

    public string DialogTitle => IsEditMode ? "编辑播放列表" : "新建播放列表";

    public string PrimaryButtonText => IsEditMode ? "保存" : "创建";

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WorkingDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SubtitleDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SourceUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DescriptionTemplate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TranslationPromptTemplate { get; set; } = string.Empty;

    public IReadOnlyList<TemplateDto> TextTemplates { get; }
    public IReadOnlyList<TemplateDto> PromptTemplates { get; }
    public bool HasTextTemplates => TextTemplates.Count > 0;
    public bool HasPromptTemplates => PromptTemplates.Count > 0;

    [ObservableProperty]
    public partial TemplateDto? SelectedTextTemplate { get; set; }

    [ObservableProperty]
    public partial TemplateDto? SelectedPromptTemplate { get; set; }

    [ObservableProperty]
    public partial string NameError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WorkingDirectoryError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SubtitleDirectoryError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SourceUrlError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasWorkingDirectoryError => !string.IsNullOrEmpty(WorkingDirectoryError);
    public bool HasSubtitleDirectoryError => !string.IsNullOrEmpty(SubtitleDirectoryError);
    public bool HasSourceUrlError => !string.IsNullOrEmpty(SourceUrlError);
    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);

    public PlaylistDetailDto? SavedPlaylist { get; private set; }

    public PlaylistEditorViewModel(
        IPlaylistService playlistService,
        IFolderPickerService folderPickerService,
        PlaylistDetailDto? existing = null,
        IReadOnlyList<TemplateDto>? templates = null)
    {
        _playlistService = playlistService;
        _folderPickerService = folderPickerService;
        _editingPlaylistId = existing?.Id;
        TextTemplates = (templates ?? []).Where(template => template.Kind == TemplateKind.Text).ToList();
        PromptTemplates = (templates ?? []).Where(template => template.Kind == TemplateKind.Prompt).ToList();

        if (existing is not null)
        {
            Name = existing.Name;
            WorkingDirectory = existing.WorkingDirectory ?? string.Empty;
            SubtitleDirectory = existing.SubtitleDirectory ?? string.Empty;
            SourceUrl = existing.SourceUrl ?? string.Empty;
            DescriptionTemplate = existing.DescriptionTemplate ?? string.Empty;
            TranslationPromptTemplate = existing.TranslationPromptTemplate ?? string.Empty;
        }
    }

    partial void OnNameErrorChanged(string value) => OnPropertyChanged(nameof(HasNameError));
    partial void OnWorkingDirectoryErrorChanged(string value) => OnPropertyChanged(nameof(HasWorkingDirectoryError));
    partial void OnSubtitleDirectoryErrorChanged(string value) => OnPropertyChanged(nameof(HasSubtitleDirectoryError));
    partial void OnSourceUrlErrorChanged(string value) => OnPropertyChanged(nameof(HasSourceUrlError));
    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));

    partial void OnNameChanged(string value)
    {
        NameError = string.Empty;
        ClearGeneralError();
    }

    partial void OnWorkingDirectoryChanged(string value)
    {
        WorkingDirectoryError = string.Empty;
        ClearGeneralError();
    }

    partial void OnSubtitleDirectoryChanged(string value)
    {
        SubtitleDirectoryError = string.Empty;
        ClearGeneralError();
    }

    partial void OnSourceUrlChanged(string value)
    {
        SourceUrlError = string.Empty;
        ClearGeneralError();
    }

    partial void OnDescriptionTemplateChanged(string value) => ClearGeneralError();

    partial void OnTranslationPromptTemplateChanged(string value) => ClearGeneralError();

    partial void OnSelectedTextTemplateChanged(TemplateDto? value)
    {
        if (value is not null)
        {
            DescriptionTemplate = value.Content;
        }
    }

    partial void OnSelectedPromptTemplateChanged(TemplateDto? value)
    {
        if (value is not null)
        {
            TranslationPromptTemplate = value.Content;
        }
    }

    [RelayCommand]
    private async Task BrowseWorkingDirectoryAsync()
    {
        var path = await _folderPickerService.PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            WorkingDirectory = path;
            WorkingDirectoryError = string.Empty;
        }
    }

    [RelayCommand]
    private async Task BrowseSubtitleDirectoryAsync()
    {
        var path = await _folderPickerService.PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            SubtitleDirectory = path;
            SubtitleDirectoryError = string.Empty;
        }
    }

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        IsSaving = true;

        try
        {
            var input = new PlaylistInput(
                Name,
                WorkingDirectory,
                SubtitleDirectory,
                SourceUrl,
                DescriptionTemplate,
                TranslationPromptTemplate);

            var result = _editingPlaylistId.HasValue
                ? await _playlistService.UpdatePlaylistAsync(_editingPlaylistId.Value, input, cancellationToken)
                : await _playlistService.CreatePlaylistAsync(input, cancellationToken);

            if (result.IsSuccess && result.Value is not null)
            {
                SavedPlaylist = result.Value;
                return true;
            }

            ApplyErrors(result);
            return false;
        }
        catch (Exception ex)
        {
            GeneralError = $"保存播放列表失败：{ex.Message}";
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ClearErrors()
    {
        NameError = string.Empty;
        WorkingDirectoryError = string.Empty;
        SubtitleDirectoryError = string.Empty;
        SourceUrlError = string.Empty;
        GeneralError = string.Empty;
    }

    private void ClearGeneralError()
    {
        if (!string.IsNullOrEmpty(GeneralError))
        {
            GeneralError = string.Empty;
        }
    }

    private void ApplyErrors(PlaylistOperationResult<PlaylistDetailDto> result)
    {
        var hasFieldError = false;

        if (result.FieldErrors.TryGetValue(PlaylistService.NameField, out var nameErr))
        {
            NameError = nameErr;
            hasFieldError = true;
        }

        if (result.FieldErrors.TryGetValue(PlaylistService.WorkingDirectoryField, out var workErr))
        {
            WorkingDirectoryError = workErr;
            hasFieldError = true;
        }

        if (result.FieldErrors.TryGetValue(PlaylistService.SubtitleDirectoryField, out var subErr))
        {
            SubtitleDirectoryError = subErr;
            hasFieldError = true;
        }

        if (result.FieldErrors.TryGetValue(PlaylistService.SourceUrlField, out var urlErr))
        {
            SourceUrlError = urlErr;
            hasFieldError = true;
        }

        if (result.FieldErrors.TryGetValue(PlaylistService.DescriptionTemplateField, out var descErr))
        {
            GeneralError = descErr;
            hasFieldError = true;
        }
        else if (result.FieldErrors.TryGetValue(PlaylistService.TranslationPromptTemplateField, out var promptErr))
        {
            GeneralError = promptErr;
            hasFieldError = true;
        }

        if (!hasFieldError && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            GeneralError = result.ErrorMessage;
        }
    }
}
