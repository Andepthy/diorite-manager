using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Transcription;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public enum TaskEditorTab
{
    Download = 0,
    Transcribe = 1,
    Translate = 2
}

/// <summary>
/// Backs the unified "创建任务" dialog. All selected stages are submitted once; the task
/// service executes them in pipeline order. Download formats are always probed live.
/// </summary>
public sealed partial class TaskEditorViewModel : ObservableObject
{
    private readonly IDownloadJobService _downloadJobService;
    private readonly IDownloadFormatService _formatService;
    private readonly Guid _playlistId;
    private readonly Guid _playlistItemId;
    private readonly string? _existingSourcePath;
    private readonly string? _existingSourceError;
    private readonly string? _subtitlePathError;
    private bool _hasExistingEnglishSubtitle;
    private bool _hasExistingChineseSubtitle;
    private YtDlpFormatCatalog? _catalog;
    private bool _suppressSelectionUpdates;

    public string VideoTitle { get; }

    public string? VideoUrl { get; }

    public ObservableCollection<string> VideoCodecOptions { get; } = [];

    public ObservableCollection<string> VideoQualityOptions { get; } = [];

    public ObservableCollection<string> AudioCodecOptions { get; } = [];

    public ObservableCollection<string> AudioQualityOptions { get; } = [];

    public ObservableCollection<LlmTranslationProfileOption> TranslationProfiles { get; } = [];

    public IReadOnlyList<string> TranscriptionModelOptions { get; } = TranscriptionJobOptions.SupportedModels;

    [ObservableProperty]
    public partial TaskEditorTab SelectedTab { get; set; } = TaskEditorTab.Download;

    [ObservableProperty]
    public partial bool DownloadVideo { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadThumbnail { get; set; } = true;

    [ObservableProperty]
    public partial bool DownloadDescription { get; set; } = true;

    [ObservableProperty]
    public partial bool KeepIntermediateFiles { get; set; }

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
    public partial bool EnableTranscription { get; set; }

    [ObservableProperty]
    public partial bool VadFilter { get; set; } = true;

    [ObservableProperty]
    public partial bool UseBatched { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedTranscriptionModelIndex { get; set; }

    [ObservableProperty]
    public partial string TranscriptionLanguage { get; set; } = TranscriptionJobOptions.DefaultLanguage;

    [ObservableProperty]
    public partial bool EnableTranslation { get; set; }

    [ObservableProperty]
    public partial bool ApplyCustomReplacements { get; set; } = true;

    [ObservableProperty]
    public partial bool ApplySanitize { get; set; } = true;

    [ObservableProperty]
    public partial bool ConvertTraditionalToSimplified { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedTranslationProfileIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool IsLoadingFormats { get; set; }

    [ObservableProperty]
    public partial string FormatLoadError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FormatNotice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool IsDownloadTabSelected => SelectedTab == TaskEditorTab.Download;

    public bool IsTranscriptionTabSelected => SelectedTab == TaskEditorTab.Transcribe;

    public bool IsTranslationTabSelected => SelectedTab == TaskEditorTab.Translate;

    public int SelectedTabIndex
    {
        get => (int)SelectedTab;
        set
        {
            if (Enum.IsDefined(typeof(TaskEditorTab), value))
            {
                SelectedTab = (TaskEditorTab)value;
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasFormatLoadError => !string.IsNullOrWhiteSpace(FormatLoadError);

    public bool HasFormatNotice => !string.IsNullOrWhiteSpace(FormatNotice);

    public bool ShowDownloadStatus => IsLoadingFormats || HasFormatLoadError || HasFormatNotice;

    public bool HasVideoFormats => _catalog is { VideoFormats.Count: > 0 };

    public bool HasAudioFormats => _catalog is { AudioFormats.Count: > 0 };

    public bool HasDownloadStep => DownloadVideo || DownloadThumbnail || DownloadDescription;

    public bool HasAnySelectedStep => HasDownloadStep || EnableTranscription || EnableTranslation;

    public bool WillDownloadMedia =>
        DownloadVideo && (IncludeVideoStream || IncludeAudioStream);

    public bool IsVideoStreamToggleEnabled => !IsLoadingFormats && HasVideoFormats && DownloadVideo;

    public bool IsAudioStreamToggleEnabled => !IsLoadingFormats && HasAudioFormats && DownloadVideo;

    public bool IsVideoOptionsEnabled =>
        IsVideoStreamToggleEnabled && IncludeVideoStream && VideoCodecOptions.Count > 0;

    public bool IsAudioOptionsEnabled =>
        IsAudioStreamToggleEnabled && IncludeAudioStream && AudioCodecOptions.Count > 0;

    public bool HasTranscriptionPrerequisiteError =>
        !string.IsNullOrWhiteSpace(TranscriptionPrerequisiteMessage);

    public bool ShowTranscriptionPrerequisiteError =>
        EnableTranscription && HasTranscriptionPrerequisiteError;

    public string TranscriptionPrerequisiteMessage
    {
        get
        {
            var problems = new List<string>();
            if (!string.IsNullOrWhiteSpace(_subtitlePathError))
            {
                problems.Add(_subtitlePathError);
            }

            if (!WillDownloadMedia && _existingSourcePath is null)
            {
                problems.Add(string.IsNullOrWhiteSpace(_existingSourceError)
                    ? "尚未找到可转录的本地媒体文件，请勾选“下载视频”，或取消“转录视频为字幕”。"
                    : $"找不到可转录的媒体文件：{_existingSourceError}");
            }

            return string.Join(" ", problems);
        }
    }

    public bool CanEnableTranslation =>
        !_hasExistingChineseSubtitle && TranslationProfiles.Count > 0;

    public string TranslationPrerequisiteMessage
    {
        get
        {
            if (_hasExistingChineseSubtitle)
            {
                return "字幕文件夹中已存在中文字幕，不能创建翻译步骤，也不会覆盖已有字幕。";
            }

            if (TranslationProfiles.Count == 0)
            {
                return "请先在“设置 → LLM 配置”中添加并保存可用的配置。";
            }

            if (!EnableTranslation)
            {
                return string.Empty;
            }

            if (SelectedTranslationProfileIndex < 0 ||
                SelectedTranslationProfileIndex >= TranslationProfiles.Count)
            {
                return "请选择用于字幕翻译的 LLM 配置。";
            }

            if (!EnableTranscription && !_hasExistingEnglishSubtitle)
            {
                return "未找到可翻译的英文字幕，请同时开启转录，或先在字幕文件夹中准备对应字幕。";
            }

            return string.Empty;
        }
    }

    public bool HasTranslationPrerequisiteError =>
        !string.IsNullOrWhiteSpace(TranslationPrerequisiteMessage);

    public string TaskPlanText
    {
        get
        {
            var steps = new List<string>();
            if (HasDownloadStep)
            {
                steps.Add("下载");
            }

            if (EnableTranscription)
            {
                steps.Add("转录");
            }

            if (EnableTranslation)
            {
                steps.Add("翻译");
            }

            return steps.Count == 0
                ? "请至少选择一个任务步骤。"
                : $"将执行：{string.Join(" → ", steps)}";
        }
    }

    public bool IsTaskPlanWarning => !HasAnySelectedStep;

    public bool CanCreateTask =>
        HasAnySelectedStep &&
        (!DownloadVideo ||
         (!IsLoadingFormats &&
          (IncludeVideoStream || IncludeAudioStream) &&
          (!IncludeVideoStream || GetSelectedVideoFormat() is not null) &&
          (!IncludeAudioStream || GetSelectedAudioFormat() is not null))) &&
        (!EnableTranscription || !HasTranscriptionPrerequisiteError) &&
        (!EnableTranslation || !HasTranslationPrerequisiteError);

    public Guid? CreatedJobId { get; private set; }

    public TaskEditorViewModel(
        IDownloadJobService downloadJobService,
        IDownloadFormatService formatService,
        Guid playlistId,
        Guid playlistItemId,
        string videoTitle,
        string? videoUrl,
        string? workingDirectory,
        string? subtitleDirectory,
        string? code,
        string? externalId,
        IReadOnlyList<LlmTranslationProfileOption> translationProfiles)
    {
        _downloadJobService = downloadJobService;
        _formatService = formatService;
        _playlistId = playlistId;
        _playlistItemId = playlistItemId;
        VideoTitle = videoTitle;
        VideoUrl = videoUrl;
        foreach (var profile in translationProfiles)
        {
            TranslationProfiles.Add(profile);
        }

        SelectedTranslationProfileIndex = TranslationProfiles.Count > 0 ? 0 : -1;

        try
        {
            _existingSourcePath = TranscriptionFiles.FindSourceVideo(workingDirectory, videoTitle, externalId);
            if (_existingSourcePath is null)
            {
                _existingSourceError = "播放列表工作文件夹中没有匹配该视频的媒体文件。";
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _existingSourceError = exception.Message;
        }

        try
        {
            var englishSubtitlePath = TranscriptionFiles.GetEnglishSubtitlePath(subtitleDirectory, code);
            var chineseSubtitlePath = TranslationFiles.GetChineseSubtitlePath(subtitleDirectory, code);
            _hasExistingEnglishSubtitle = File.Exists(englishSubtitlePath);
            _hasExistingChineseSubtitle = File.Exists(chineseSubtitlePath);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _subtitlePathError = exception.Message;
        }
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
            RaiseEditorStateChanged();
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

    partial void OnSelectedTabChanged(TaskEditorTab value)
    {
        OnPropertyChanged(nameof(SelectedTabIndex));
        OnPropertyChanged(nameof(IsDownloadTabSelected));
        OnPropertyChanged(nameof(IsTranscriptionTabSelected));
        OnPropertyChanged(nameof(IsTranslationTabSelected));
    }

    partial void OnDownloadVideoChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnIncludeVideoStreamChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnIncludeAudioStreamChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnDownloadThumbnailChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnDownloadDescriptionChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnKeepIntermediateFilesChanged(bool value) => ClearError();

    partial void OnEnableTranscriptionChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnEnableTranslationChanged(bool value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnSelectedTranslationProfileIndexChanged(int value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnApplyCustomReplacementsChanged(bool value) => ClearError();

    partial void OnApplySanitizeChanged(bool value) => ClearError();

    partial void OnConvertTraditionalToSimplifiedChanged(bool value) => ClearError();

    partial void OnVadFilterChanged(bool value) => ClearError();

    partial void OnUseBatchedChanged(bool value) => ClearError();

    partial void OnSelectedTranscriptionModelIndexChanged(int value) => ClearError();

    partial void OnTranscriptionLanguageChanged(string value) => ClearError();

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

        RaiseEditorStateChanged();
    }

    partial void OnSelectedVideoQualityIndexChanged(int value)
    {
        ClearError();
        RaiseEditorStateChanged();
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

        RaiseEditorStateChanged();
    }

    partial void OnSelectedAudioQualityIndexChanged(int value)
    {
        ClearError();
        RaiseEditorStateChanged();
    }

    partial void OnIsLoadingFormatsChanged(bool value) => RaiseEditorStateChanged();

    partial void OnFormatLoadErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasFormatLoadError));
        OnPropertyChanged(nameof(ShowDownloadStatus));
    }

    partial void OnFormatNoticeChanged(string value)
    {
        OnPropertyChanged(nameof(HasFormatNotice));
        OnPropertyChanged(nameof(ShowDownloadStatus));
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearError();
        if (DownloadVideo && IsLoadingFormats)
        {
            ErrorMessage = "正在获取可用下载格式，请稍候。";
            return false;
        }

        if (EnableTranscription && HasTranscriptionPrerequisiteError)
        {
            ErrorMessage = TranscriptionPrerequisiteMessage;
            return false;
        }

        if (EnableTranslation && HasTranslationPrerequisiteError)
        {
            ErrorMessage = TranslationPrerequisiteMessage;
            return false;
        }

        var workflow = new TaskWorkflowOptions(
            BuildDownloadOptions(),
            EnableTranscription,
            BuildTranscriptionOptions(),
            BuildTranslationOptions());
        var validationError = TaskWorkflowValidation.ValidateForCreation(workflow);
        if (validationError is not null)
        {
            ErrorMessage = validationError;
            return false;
        }

        try
        {
            var result = await _downloadJobService.CreateTaskAsync(
                _playlistId,
                _playlistItemId,
                workflow,
                cancellationToken);
            if (!result.IsSuccess)
            {
                ErrorMessage = result.ErrorMessage ?? "创建任务失败。";
                return false;
            }

            CreatedJobId = result.JobId;
            return true;
        }
        catch (Exception exception)
        {
            ErrorMessage = $"创建任务失败：{exception.Message}";
            return false;
        }
    }

    private DownloadJobOptions BuildDownloadOptions()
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
            AudioFormatId = DownloadVideo && IncludeAudioStream ? audioFormat?.FormatId : null,
            VideoFormatSizeBytes = DownloadVideo && IncludeVideoStream ? videoFormat?.FileSizeBytes : null,
            AudioFormatSizeBytes = DownloadVideo && IncludeAudioStream ? audioFormat?.FileSizeBytes : null,
            KeepIntermediateFiles = DownloadVideo && KeepIntermediateFiles
        };
    }

    private TranscriptionJobOptions BuildTranscriptionOptions()
    {
        var model = SelectedTranscriptionModelIndex >= 0 &&
                    SelectedTranscriptionModelIndex < TranscriptionModelOptions.Count
            ? TranscriptionModelOptions[SelectedTranscriptionModelIndex]
            : TranscriptionJobOptions.DefaultModel;
        return new TranscriptionJobOptions(VadFilter, UseBatched, model, TranscriptionLanguage);
    }

    private TranslationJobOptions? BuildTranslationOptions()
    {
        if (!EnableTranslation)
        {
            return null;
        }

        if (SelectedTranslationProfileIndex < 0 ||
            SelectedTranslationProfileIndex >= TranslationProfiles.Count)
        {
            throw new InvalidOperationException("请选择用于字幕翻译的 LLM 配置。");
        }

        return new TranslationJobOptions(
            TranslationProfiles[SelectedTranslationProfileIndex].Id,
            new TranslationPostProcessingOptions(
                ApplyCustomReplacements,
                ApplySanitize,
                ConvertTraditionalToSimplified));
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
            VideoQualityOptions.Add(DownloadFormatFormatter.FormatVideoQuality(format));
        }

        SelectedVideoQualityIndex = VideoQualityOptions.Count > 0 ? 0 : -1;
    }

    private void FillAudioQualityOptions(int codecIndex)
    {
        AudioQualityOptions.Clear();
        var formats = GetAudioFormatsForCodec(codecIndex);
        foreach (var format in formats)
        {
            AudioQualityOptions.Add(DownloadFormatFormatter.FormatAudioQuality(format));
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

    private void RaiseEditorStateChanged()
    {
        OnPropertyChanged(nameof(HasVideoFormats));
        OnPropertyChanged(nameof(HasAudioFormats));
        OnPropertyChanged(nameof(ShowDownloadStatus));
        OnPropertyChanged(nameof(HasDownloadStep));
        OnPropertyChanged(nameof(HasAnySelectedStep));
        OnPropertyChanged(nameof(WillDownloadMedia));
        OnPropertyChanged(nameof(IsVideoStreamToggleEnabled));
        OnPropertyChanged(nameof(IsAudioStreamToggleEnabled));
        OnPropertyChanged(nameof(IsVideoOptionsEnabled));
        OnPropertyChanged(nameof(IsAudioOptionsEnabled));
        OnPropertyChanged(nameof(TranscriptionPrerequisiteMessage));
        OnPropertyChanged(nameof(HasTranscriptionPrerequisiteError));
        OnPropertyChanged(nameof(ShowTranscriptionPrerequisiteError));
        OnPropertyChanged(nameof(CanEnableTranslation));
        OnPropertyChanged(nameof(TranslationPrerequisiteMessage));
        OnPropertyChanged(nameof(HasTranslationPrerequisiteError));
        OnPropertyChanged(nameof(TaskPlanText));
        OnPropertyChanged(nameof(IsTaskPlanWarning));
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
