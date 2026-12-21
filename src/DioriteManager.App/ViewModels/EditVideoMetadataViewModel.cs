using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Playlists;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// ViewModel for the "编辑元数据" dialog: the optional custom two-character code
/// and the optional value substituted for {custom} in description templates.
/// </summary>
public sealed partial class EditVideoMetadataViewModel : ObservableObject
{
    private readonly IPlaylistService _playlistService;
    private readonly Guid _playlistId;
    private readonly Guid _itemId;

    public string VideoTitle { get; }

    [ObservableProperty]
    public partial string CustomCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomPlaceholder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomCodeError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CustomPlaceholderError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    public bool HasCustomCodeError => !string.IsNullOrEmpty(CustomCodeError);

    public bool HasCustomPlaceholderError => !string.IsNullOrEmpty(CustomPlaceholderError);

    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);

    public PlaylistDetailDto? SavedDetail { get; private set; }

    public EditVideoMetadataViewModel(
        IPlaylistService playlistService,
        Guid playlistId,
        Guid itemId,
        string videoTitle,
        string? customCode,
        string? customPlaceholder)
    {
        _playlistService = playlistService;
        _playlistId = playlistId;
        _itemId = itemId;
        VideoTitle = videoTitle;
        CustomCode = customCode ?? string.Empty;
        CustomPlaceholder = customPlaceholder ?? string.Empty;
    }

    partial void OnCustomCodeChanged(string value)
    {
        CustomCodeError = string.Empty;
        ClearGeneralError();
    }

    partial void OnCustomPlaceholderChanged(string value)
    {
        CustomPlaceholderError = string.Empty;
        ClearGeneralError();
    }

    partial void OnCustomCodeErrorChanged(string value) => OnPropertyChanged(nameof(HasCustomCodeError));

    partial void OnCustomPlaceholderErrorChanged(string value) => OnPropertyChanged(nameof(HasCustomPlaceholderError));

    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        CustomCodeError = string.Empty;
        CustomPlaceholderError = string.Empty;
        GeneralError = string.Empty;

        try
        {
            var result = await _playlistService.UpdateVideoMetadataAsync(
                _playlistId,
                _itemId,
                CustomCode,
                CustomPlaceholder,
                cancellationToken);
            if (result.IsSuccess && result.Value is not null)
            {
                SavedDetail = result.Value;
                return true;
            }

            if (result.FieldErrors.TryGetValue("CustomCode", out var codeError))
            {
                CustomCodeError = codeError;
            }

            if (result.FieldErrors.TryGetValue("CustomPlaceholder", out var placeholderError))
            {
                CustomPlaceholderError = placeholderError;
            }

            if (!HasCustomCodeError && !HasCustomPlaceholderError)
            {
                GeneralError = result.ErrorMessage ?? "保存视频元数据失败。";
            }

            return false;
        }
        catch (Exception ex)
        {
            GeneralError = $"保存视频元数据失败：{ex.Message}";
            return false;
        }
    }

    private void ClearGeneralError()
    {
        if (!string.IsNullOrEmpty(GeneralError))
        {
            GeneralError = string.Empty;
        }
    }
}
