using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// Backs the "创建任务" dialog. Stream choices are never hard-coded: on dialog open
/// it asks yt-dlp for the current video's formats and only offers those actual choices.
/// </summary>
public sealed partial class DownloadJobEditorViewModel : ObservableObject
{
    private readonly IDownloadJobService _downloadJobService;
    private readonly IDownloadFormatService _formatService;
    private readonly Guid _playlistId;
    private readonly Guid _playlistItemId;
    private YtDlpFormatCatalog? _catalog;
    private bool _suppressSelectionUpdates;

    public string VideoTitle { get; }

    public string? VideoUrl { get; }

    public ObservableCollection<string> VideoCodecOptions { get; } = [];

    public ObservableCollection<string> VideoQualityOptions { get; } = [];

    public ObservableCollection<string> AudioCodecOptions { get; } = [];

    public ObservableCollection<string> AudioQualityOptions { get; } = [];

    [ObservableProperty]
    public partial bool DownloadVideo { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadThumbnail { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadDescription { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeVideoStream { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeAudioStream { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedVideoCodecIndex { get; set; } = -1;

    [ObservableProperty]
    public partial int SelectedVideoQualityIndex { get; set; } = -1;

    [ObservableProperty]
    public partial int SelectedAudioCodecIndex { get; set; } = -1;

    [ObservableProperty]
    public partial int SelectedAudioQualityIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool IsLoadingFormats { get; set; }

    [ObservableProperty]
    public partial string FormatLoadError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FormatNotice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasFormatLoadError => !string.IsNullOrWhiteSpace(FormatLoadError);

    public bool HasFormatNotice => !string.IsNullOrWhiteSpace(FormatNotice);

    public bool HasVideoFormats => _catalog is { VideoFormats.Count: > 0 };

    public bool HasAudioFormats => _catalog is { AudioFormats.Count: > 0 };

    public bool IsVideoStreamToggleEnabled => !IsLoadingFormats && HasVideoFormats && DownloadVideo;

    public bool IsAudioStreamToggleEnabled => !IsLoadingFormats && HasAudioFormats && DownloadVideo;

    public bool IsVideoOptionsEnabled =>
        IsVideoStreamToggleEnabled && IncludeVideoStream && VideoCodecOptions.Count > 0;

    public bool IsAudioOptionsEnabled =>
        IsAudioStreamToggleEnabled && IncludeAudioStream && AudioCodecOptions.Count > 0;

    public bool CanCreateTask =>
        !IsLoadingFormats &&
        (DownloadVideo || DownloadThumbnail || DownloadDescription) &&
        (!DownloadVideo ||
         ((IncludeVideoStream || IncludeAudioStream) &&
          (!IncludeVideoStream || GetSelectedVideoFormat() is not null) &&
          (!IncludeAudioStream || GetSelectedAudioFormat() is not null)));

    public Guid? CreatedJobId { get; private set; }

    public DownloadJobEditorViewModel(
        IDownloadJobService downloadJobService,
        IDownloadFormatService formatService,
        Guid playlistId,
        Guid playlistItemId,
        string videoTitle,
        string? videoUrl)
    {
        _downloadJobService = downloadJobService;
        _formatService = formatService;
        _playlistId = playlistId;
        _playlistItemId = playlistItemId;
        VideoTitle = videoTitle;
        VideoUrl = videoUrl;
    }

    public async Task LoadFormatsAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoadingFormats || _catalog is not null)
        {
            return;
        }

        IsLoadingFormats = true;
        FormatLoadError = string.Empty;
        FormatNotice = string.Empty;
        ErrorMessage = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(VideoUrl))
            {
                throw new InvalidOperationException("视频缺少 URL，无法获取可用的下载格式。");
            }

            var catalog = await _formatService.GetAvailableFormatsAsync(VideoUrl, cancellationToken);
            _catalog = catalog;
            PopulateFormatOptions();
            if (!HasVideoFormats && !HasAudioFormats)
            {
                IncludeVideoStream = false;
                IncludeAudioStream = false;
                FormatLoadError = "yt-dlp 未返回可用的独立视频流或音频流格式。";
            }
            else if (!HasVideoFormats)
            {
                IncludeVideoStream = false;
                FormatNotice = "该视频没有可独立选择的视频流，请使用音频流或只下载附加内容。";
            }
            else if (!HasAudioFormats)
            {
                IncludeAudioStream = false;
                FormatNotice = "该视频没有可独立选择的音频流，将仅使用视频流。";
            }
        }
        catch (Exception exception)
        {
            _catalog = null;
            ClearFormatOptions();
            FormatLoadError = $"获取可用格式失败：{exception.Message}";
        }
        finally
        {
            IsLoadingFormats = false;
            RaiseFormatStateChanged();
        }
    }

    [RelayCommand]
    private async Task RetryFormatsAsync()
    {
        if (IsLoadingFormats)
        {
            return;
        }

        _catalog = null;
        ClearFormatOptions();
        await LoadFormatsAsync();
    }

    partial void OnDownloadVideoChanged(bool value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnIncludeVideoStreamChanged(bool value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnIncludeAudioStreamChanged(bool value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnDownloadThumbnailChanged(bool value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnDownloadDescriptionChanged(bool value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnSelectedVideoCodecIndexChanged(int value)
    {
        ClearError();
        if (_suppressSelectionUpdates)
        {
            return;
        }

        _suppressSelectionUpdates = true;
        try
        {
            FillVideoQualityOptions(value);
        }
        finally
        {
            _suppressSelectionUpdates = false;
        }

        RaiseFormatStateChanged();
    }

    partial void OnSelectedVideoQualityIndexChanged(int value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnSelectedAudioCodecIndexChanged(int value)
    {
        ClearError();
        if (_suppressSelectionUpdates)
        {
            return;
        }

        _suppressSelectionUpdates = true;
        try
        {
            FillAudioQualityOptions(value);
        }
        finally
        {
            _suppressSelectionUpdates = false;
        }

        RaiseFormatStateChanged();
    }

    partial void OnSelectedAudioQualityIndexChanged(int value)
    {
        ClearError();
        RaiseFormatStateChanged();
    }

    partial void OnIsLoadingFormatsChanged(bool value) => RaiseFormatStateChanged();

    partial void OnFormatLoadErrorChanged(string value) => OnPropertyChanged(nameof(HasFormatLoadError));

    partial void OnFormatNoticeChanged(string value) => OnPropertyChanged(nameof(HasFormatNotice));

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearError();
        if (IsLoadingFormats)
        {
            ErrorMessage = "正在获取可用格式，请稍候。";
            return false;
        }

        var options = BuildOptions();
        var validationError = DownloadJobValidation.ValidateForCreation(options);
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

    private DownloadJobOptions BuildOptions()
    {
        var videoFormat = GetSelectedVideoFormat();
        var audioFormat = GetSelectedAudioFormat();
        return new DownloadJobOptions
        {
            DownloadVideo = DownloadVideo,
            DownloadThumbnail = DownloadThumbnail,
            DownloadDescription = DownloadDescription,
            IncludeVideoStream = IncludeVideoStream,
            IncludeAudioStream = IncludeAudioStream,
            VideoFormatId = DownloadVideo && IncludeVideoStream ? videoFormat?.FormatId : null,
            AudioFormatId = DownloadVideo && IncludeAudioStream ? audioFormat?.FormatId : null
        };
    }

    private void PopulateFormatOptions()
    {
        if (_catalog is null)
        {
            return;
        }

        _suppressSelectionUpdates = true;
        try
        {
            VideoCodecOptions.Clear();
            VideoQualityOptions.Clear();
            AudioCodecOptions.Clear();
            AudioQualityOptions.Clear();

            foreach (var codec in OrderVideos(_catalog.VideoFormats).GroupBy(format => format.Codec))
            {
                VideoCodecOptions.Add(codec.Key);
            }

            SelectedVideoCodecIndex = VideoCodecOptions.Count > 0 ? 0 : -1;
            FillVideoQualityOptions(SelectedVideoCodecIndex);

            foreach (var codec in OrderAudios(_catalog.AudioFormats).GroupBy(format => format.Codec))
            {
                AudioCodecOptions.Add(codec.Key);
            }

            SelectedAudioCodecIndex = AudioCodecOptions.Count > 0 ? 0 : -1;
            FillAudioQualityOptions(SelectedAudioCodecIndex);
        }
        finally
        {
            _suppressSelectionUpdates = false;
        }
    }

    private void ClearFormatOptions()
    {
        _suppressSelectionUpdates = true;
        try
        {
            VideoCodecOptions.Clear();
            VideoQualityOptions.Clear();
            AudioCodecOptions.Clear();
            AudioQualityOptions.Clear();
            SelectedVideoCodecIndex = -1;
            SelectedVideoQualityIndex = -1;
            SelectedAudioCodecIndex = -1;
            SelectedAudioQualityIndex = -1;
        }
        finally
        {
            _suppressSelectionUpdates = false;
        }
    }

    private void FillVideoQualityOptions(int codecIndex)
    {
        VideoQualityOptions.Clear();
        var formats = GetVideoFormatsForCodec(codecIndex);
        foreach (var format in formats)
        {
            VideoQualityOptions.Add(FormatVideoQuality(format));
        }

        SelectedVideoQualityIndex = VideoQualityOptions.Count > 0 ? 0 : -1;
    }

    private void FillAudioQualityOptions(int codecIndex)
    {
        AudioQualityOptions.Clear();
        var formats = GetAudioFormatsForCodec(codecIndex);
        foreach (var format in formats)
        {
            AudioQualityOptions.Add(FormatAudioQuality(format));
        }

        SelectedAudioQualityIndex = AudioQualityOptions.Count > 0 ? 0 : -1;
    }

    private IReadOnlyList<YtDlpVideoFormat> GetVideoFormatsForCodec(int codecIndex)
    {
        if (_catalog is null || codecIndex < 0 || codecIndex >= VideoCodecOptions.Count)
        {
            return [];
        }

        var codec = VideoCodecOptions[codecIndex];
        return OrderVideos(_catalog.VideoFormats.Where(format => format.Codec == codec)).ToList();
    }

    private IReadOnlyList<YtDlpAudioFormat> GetAudioFormatsForCodec(int codecIndex)
    {
        if (_catalog is null || codecIndex < 0 || codecIndex >= AudioCodecOptions.Count)
        {
            return [];
        }

        var codec = AudioCodecOptions[codecIndex];
        return OrderAudios(_catalog.AudioFormats.Where(format => format.Codec == codec)).ToList();
    }

    private YtDlpVideoFormat? GetSelectedVideoFormat()
    {
        var formats = GetVideoFormatsForCodec(SelectedVideoCodecIndex);
        return SelectedVideoQualityIndex >= 0 && SelectedVideoQualityIndex < formats.Count
            ? formats[SelectedVideoQualityIndex]
            : null;
    }

    private YtDlpAudioFormat? GetSelectedAudioFormat()
    {
        var formats = GetAudioFormatsForCodec(SelectedAudioCodecIndex);
        return SelectedAudioQualityIndex >= 0 && SelectedAudioQualityIndex < formats.Count
            ? formats[SelectedAudioQualityIndex]
            : null;
    }

    private static IEnumerable<YtDlpVideoFormat> OrderVideos(IEnumerable<YtDlpVideoFormat> formats) =>
        formats
            .OrderByDescending(format => format.Height ?? 0)
            .ThenByDescending(format => format.Fps ?? 0)
            .ThenByDescending(format => format.BitrateKbps ?? 0)
            .ThenBy(format => format.FormatId, StringComparer.Ordinal);

    private static IEnumerable<YtDlpAudioFormat> OrderAudios(IEnumerable<YtDlpAudioFormat> formats) =>
        formats
            .OrderByDescending(format => format.BitrateKbps ?? 0)
            .ThenBy(format => format.Codec, StringComparer.Ordinal)
            .ThenBy(format => format.FormatId, StringComparer.Ordinal);

    private static string FormatVideoQuality(YtDlpVideoFormat format)
    {
        var resolution = format.Height is > 0
            ? $"{format.Height.Value.ToString(CultureInfo.InvariantCulture)}p"
            : "未知分辨率";
        var fps = format.Fps is > 0
            ? Math.Round(format.Fps.Value).ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        var bitrate = format.BitrateKbps is > 0
            ? $" · {format.BitrateKbps.Value.ToString("0", CultureInfo.InvariantCulture)} kbps"
            : string.Empty;
        var container = string.IsNullOrWhiteSpace(format.Container) ? string.Empty : $" · {format.Container}";
        return $"{resolution}{fps}{container}{bitrate} [{format.FormatId}]";
    }

    private static string FormatAudioQuality(YtDlpAudioFormat format)
    {
        var bitrate = format.BitrateKbps is > 0
            ? $"{format.BitrateKbps.Value.ToString("0", CultureInfo.InvariantCulture)} kbps"
            : "未知码率";
        var container = string.IsNullOrWhiteSpace(format.Container) ? string.Empty : $" · {format.Container}";
        return $"{bitrate}{container} [{format.FormatId}]";
    }

    private void RaiseFormatStateChanged()
    {
        OnPropertyChanged(nameof(HasVideoFormats));
        OnPropertyChanged(nameof(HasAudioFormats));
        OnPropertyChanged(nameof(IsVideoStreamToggleEnabled));
        OnPropertyChanged(nameof(IsAudioStreamToggleEnabled));
        OnPropertyChanged(nameof(IsVideoOptionsEnabled));
        OnPropertyChanged(nameof(IsAudioOptionsEnabled));
        OnPropertyChanged(nameof(CanCreateTask));
    }

    private void ClearError()
    {
        if (!string.IsNullOrEmpty(ErrorMessage))
        {
            ErrorMessage = string.Empty;
        }
    }
}
