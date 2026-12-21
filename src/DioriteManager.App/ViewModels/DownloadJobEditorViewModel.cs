using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Jobs;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// ViewModel backing the "创建任务" dialog. Persists all options through
/// IDownloadJobService; no process or file system work happens here.
/// </summary>
public sealed partial class DownloadJobEditorViewModel : ObservableObject
{
    private readonly IDownloadJobService _downloadJobService;
    private readonly Guid _playlistId;
    private readonly Guid _playlistItemId;

    public string VideoTitle { get; }

    public IReadOnlyList<string> VideoCodecOptions { get; } = ["av01", "vp9", "avc1"];

    public IReadOnlyList<string> VideoQualityOptions { get; } = ["1080p60", "1440p60", "2160p60"];

    public IReadOnlyList<string> AudioCodecOptions { get; } = ["opus", "mp4a"];

    public IReadOnlyList<string> AudioQualityOptions { get; } = ["medium", "low"];

    [ObservableProperty]
    public partial bool DownloadVideo { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadThumbnail { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadDescription { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeVideoStream { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedVideoCodecIndex { get; set; }

    [ObservableProperty]
    public partial int SelectedVideoQualityIndex { get; set; }

    [ObservableProperty]
    public partial bool IncludeAudioStream { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedAudioCodecIndex { get; set; }

    [ObservableProperty]
    public partial int SelectedAudioQualityIndex { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsVideoOptionsEnabled => DownloadVideo && IncludeVideoStream;

    public bool IsAudioOptionsEnabled => DownloadVideo && IncludeAudioStream;

    public Guid? CreatedJobId { get; private set; }

    public DownloadJobEditorViewModel(
        IDownloadJobService downloadJobService,
        Guid playlistId,
        Guid playlistItemId,
        string videoTitle)
    {
        _downloadJobService = downloadJobService;
        _playlistId = playlistId;
        _playlistItemId = playlistItemId;
        VideoTitle = videoTitle;
    }

    partial void OnDownloadVideoChanged(bool value)
    {
        ClearError();
        OnPropertyChanged(nameof(IsVideoOptionsEnabled));
        OnPropertyChanged(nameof(IsAudioOptionsEnabled));
    }

    partial void OnIncludeVideoStreamChanged(bool value)
    {
        ClearError();
        OnPropertyChanged(nameof(IsVideoOptionsEnabled));
    }

    partial void OnIncludeAudioStreamChanged(bool value)
    {
        ClearError();
        OnPropertyChanged(nameof(IsAudioOptionsEnabled));
    }

    partial void OnDownloadThumbnailChanged(bool value) => ClearError();

    partial void OnDownloadDescriptionChanged(bool value) => ClearError();

    partial void OnSelectedVideoCodecIndexChanged(int value) => ClearError();

    partial void OnSelectedVideoQualityIndexChanged(int value) => ClearError();

    partial void OnSelectedAudioCodecIndexChanged(int value) => ClearError();

    partial void OnSelectedAudioQualityIndexChanged(int value) => ClearError();

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearError();
        var options = BuildOptions();
        var validationError = DownloadJobValidation.Validate(options);
        if (validationError is not null)
        {
            ErrorMessage = validationError;
            return false;
        }

        try
        {
            var result = await _downloadJobService.CreateDownloadJobAsync(
                _playlistId,
                _playlistItemId,
                options,
                cancellationToken);
            if (!result.IsSuccess)
            {
                ErrorMessage = result.ErrorMessage ?? "创建下载任务失败。";
                return false;
            }

            CreatedJobId = result.JobId;
            return true;
        }
        catch (Exception exception)
        {
            ErrorMessage = $"创建下载任务失败：{exception.Message}";
            return false;
        }
    }

    private DownloadJobOptions BuildOptions() => new()
    {
        DownloadVideo = DownloadVideo,
        DownloadThumbnail = DownloadThumbnail,
        DownloadDescription = DownloadDescription,
        IncludeVideoStream = IncludeVideoStream,
        VideoCodec = (DownloadVideoCodec)Math.Clamp(SelectedVideoCodecIndex, 0, 2),
        VideoQuality = (DownloadVideoQuality)Math.Clamp(SelectedVideoQualityIndex, 0, 2),
        IncludeAudioStream = IncludeAudioStream,
        AudioCodec = (DownloadAudioCodec)Math.Clamp(SelectedAudioCodecIndex, 0, 1),
        AudioQuality = (DownloadAudioQuality)Math.Clamp(SelectedAudioQualityIndex, 0, 1)
    };

    private void ClearError()
    {
        if (!string.IsNullOrEmpty(ErrorMessage))
        {
            ErrorMessage = string.Empty;
        }
    }
}
