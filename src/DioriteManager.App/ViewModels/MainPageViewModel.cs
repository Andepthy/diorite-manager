using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Playlists;
using DioriteManager.Application.Synchronization;
using DioriteManager.Application.Templates;
using DioriteManager.Application.Transcription;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Templates;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DioriteManager.App.ViewModels;

public enum AppSection
{
    Playlists = 0,
    Logs = 1,
    Settings = 2,
    Templates = 3
}

/// <summary>
/// ViewModel orchestrating the main navigation shell, playlist sidebar, and detail view.
/// </summary>
public sealed partial class MainPageViewModel : ObservableObject
{
    private readonly IPlaylistService _playlistService;
    private readonly IFolderPickerService _folderPickerService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IPlaylistSyncService _playlistSyncService;
    private readonly IDownloadJobService _downloadJobService;
    private readonly IDownloadFormatService _downloadFormatService;
    private readonly IVideoMetadataService _videoMetadataService;
    private readonly IVideoAssetOpenService _videoAssetOpenService;
    private readonly ITemplateService _templateService;
    private readonly IJobLogReader _jobLogReader;
    private readonly IFileLauncher _fileLauncher;
    private readonly DatabaseInitializer _databaseInitializer;
    private readonly DispatcherQueue? _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

    private bool _isInitialized;
    private CancellationTokenSource? _syncCancellation;
    private CancellationTokenSource? _statusDismissal;

    public SettingsViewModel Settings { get; }

    public ObservableCollection<PlaylistListItemViewModel> Playlists { get; } = [];

    public ObservableCollection<PlaylistVideoRowViewModel> CurrentVideos { get; } = [];

    public ObservableCollection<JobListItemViewModel> Jobs { get; } = [];

    public ObservableCollection<TemplateListItemViewModel> Templates { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingJobs { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingTemplates { get; set; }

    [ObservableProperty]
    public partial bool IsNavigationPaneOpen { get; set; } = true;

    [ObservableProperty]
    public partial AppSection ActiveSection { get; set; } = AppSection.Playlists;

    [ObservableProperty]
    public partial PlaylistListItemViewModel? SelectedPlaylistItem { get; set; }

    [ObservableProperty]
    public partial PlaylistDetailDto? CurrentPlaylist { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusError { get; set; }

    [ObservableProperty]
    public partial bool IsStatusOpen { get; set; }

    [ObservableProperty]
    public partial bool IsSyncing { get; set; }

    [ObservableProperty]
    public partial bool IsPlaylistGridView { get; set; } = true;

    public bool IsContentVisible => !IsLoading;

    public bool IsPlaylistListView => !IsPlaylistGridView;

    public bool IsPlaylistsSectionVisible => ActiveSection == AppSection.Playlists;
    public bool IsLogsSectionVisible => ActiveSection == AppSection.Logs;
    public bool IsSettingsSectionVisible => ActiveSection == AppSection.Settings;
    public bool IsTemplatesSectionVisible => ActiveSection == AppSection.Templates;

    public bool ShowPlaylistsOverviewState =>
        ActiveSection == AppSection.Playlists && SelectedPlaylistItem is null && !IsLoading;

    public bool ShowEmptyPlaylistsState => ShowPlaylistsOverviewState && Playlists.Count == 0;

    public bool ShowPlaylistDetailState =>
        ActiveSection == AppSection.Playlists && CurrentPlaylist is not null;

    public bool ShowNoVideosState =>
        CurrentPlaylist is not null && CurrentVideos.Count == 0;

    public bool ShowEmptyJobsState =>
        ActiveSection == AppSection.Logs && !IsLoadingJobs && Jobs.Count == 0;

    public bool ShowEmptyTemplatesState =>
        ActiveSection == AppSection.Templates && !IsLoadingTemplates && Templates.Count == 0;

    public string CurrentPlaylistTitle => CurrentPlaylist?.Name ?? string.Empty;

    public string CurrentPlaylistMetadata
    {
        get
        {
            if (CurrentPlaylist is null)
            {
                return string.Empty;
            }

            var syncText = CurrentPlaylist.LastSyncedAtUtc.HasValue
                ? FormatRelativeSyncTime(CurrentPlaylist.LastSyncedAtUtc.Value)
                : "尚未同步";

            return $"上次同步时间：{syncText} · {CurrentPlaylist.Items.Count} 个视频";
        }
    }

    public bool CanOpenWorkingDirectory => !string.IsNullOrWhiteSpace(CurrentPlaylist?.WorkingDirectory);

    public bool CanOpenSubtitleDirectory => !string.IsNullOrWhiteSpace(CurrentPlaylist?.SubtitleDirectory);

    public string WorkingDirectoryToolTip =>
        CanOpenWorkingDirectory
            ? $"打开工作文件夹：{CurrentPlaylist!.WorkingDirectory}"
            : "尚未配置工作文件夹，可在“编辑播放列表”中设置";

    public string SubtitleDirectoryToolTip =>
        CanOpenSubtitleDirectory
            ? $"打开字幕文件夹：{CurrentPlaylist!.SubtitleDirectory}"
            : "尚未配置字幕文件夹，可在“编辑播放列表”中设置";

    public bool CanSyncCurrentPlaylist =>
        CurrentPlaylist is not null &&
        !IsSyncing &&
        !string.IsNullOrWhiteSpace(CurrentPlaylist.SourceUrl);

    public bool CanCancelSync => IsSyncing;

    public string SyncButtonToolTip
    {
        get
        {
            if (CurrentPlaylist is null)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(CurrentPlaylist.SourceUrl))
            {
                return "请先编辑播放列表并填写 YouTube URL";
            }

            return IsSyncing ? "正在同步播放列表…" : "从 YouTube 播放列表获取视频信息（yt-dlp）";
        }
    }

    public ImageSource? CurrentPlaylistThumbnail
    {
        get
        {
            var path = CurrentPlaylist?.ThumbnailPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                var image = new BitmapImage { CreateOptions = BitmapCreateOptions.IgnoreImageCache };
                image.UriSource = new Uri(path, UriKind.Absolute);
                return image;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Unable to load playlist thumbnail: {exception}");
                return null;
            }
        }
    }

    public bool ShowThumbnailPlaceholder => CurrentPlaylistThumbnail is null;

    public MainPageViewModel(
        IPlaylistService playlistService,
        IPlaylistSyncService playlistSyncService,
        IDownloadFormatService downloadFormatService,
        IDownloadJobService downloadJobService,
        IVideoMetadataService videoMetadataService,
        IVideoAssetOpenService videoAssetOpenService,
        ITemplateService templateService,
        IJobLogReader jobLogReader,
        IFileLauncher fileLauncher,
        IFolderPickerService folderPickerService,
        IFolderLauncher folderLauncher,
        DatabaseInitializer databaseInitializer,
        SettingsViewModel settings)
    {
        _playlistService = playlistService;
        _playlistSyncService = playlistSyncService;
        _downloadFormatService = downloadFormatService;
        _downloadJobService = downloadJobService;
        _videoMetadataService = videoMetadataService;
        _videoAssetOpenService = videoAssetOpenService;
        _templateService = templateService;
        _jobLogReader = jobLogReader;
        _fileLauncher = fileLauncher;
        _folderPickerService = folderPickerService;
        _folderLauncher = folderLauncher;
        _databaseInitializer = databaseInitializer;
        Settings = settings;
        Settings.NotificationRequested += OnSettingsNotificationRequested;
        _downloadJobService.PlaylistChanged += OnDownloadJobsPlaylistChanged;
    }

    partial void OnActiveSectionChanged(AppSection value)
    {
        OnPropertyChanged(nameof(IsPlaylistsSectionVisible));
        OnPropertyChanged(nameof(IsLogsSectionVisible));
        OnPropertyChanged(nameof(IsSettingsSectionVisible));
        OnPropertyChanged(nameof(IsTemplatesSectionVisible));
        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));
        OnPropertyChanged(nameof(ShowPlaylistDetailState));
        OnPropertyChanged(nameof(ShowEmptyJobsState));
        OnPropertyChanged(nameof(ShowEmptyTemplatesState));
    }

    partial void OnIsLoadingJobsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyJobsState));
    }

    partial void OnIsLoadingTemplatesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyTemplatesState));
    }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsContentVisible));
        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));
    }

    partial void OnIsPlaylistGridViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPlaylistListView));
    }

    partial void OnIsSyncingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSyncCurrentPlaylist));
        OnPropertyChanged(nameof(CanCancelSync));
        OnPropertyChanged(nameof(SyncButtonToolTip));
        SyncCurrentPlaylistCommand.NotifyCanExecuteChanged();
        CancelSyncCommand.NotifyCanExecuteChanged();
    }

    partial void OnCurrentPlaylistChanged(PlaylistDetailDto? value)
    {
        OnPropertyChanged(nameof(ShowPlaylistDetailState));
        OnPropertyChanged(nameof(ShowNoVideosState));
        OnPropertyChanged(nameof(CurrentPlaylistTitle));
        OnPropertyChanged(nameof(CurrentPlaylistMetadata));
        OnPropertyChanged(nameof(CanOpenWorkingDirectory));
        OnPropertyChanged(nameof(CanOpenSubtitleDirectory));
        OnPropertyChanged(nameof(WorkingDirectoryToolTip));
        OnPropertyChanged(nameof(SubtitleDirectoryToolTip));
        OnPropertyChanged(nameof(CurrentPlaylistThumbnail));
        OnPropertyChanged(nameof(ShowThumbnailPlaceholder));
        OnPropertyChanged(nameof(CanSyncCurrentPlaylist));
        OnPropertyChanged(nameof(SyncButtonToolTip));
        OpenWorkingDirectoryCommand.NotifyCanExecuteChanged();
        OpenSubtitleDirectoryCommand.NotifyCanExecuteChanged();
        SyncCurrentPlaylistCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedPlaylistItemChanged(PlaylistListItemViewModel? value)
    {
        if (value is not null && ActiveSection != AppSection.Playlists)
        {
            ActiveSection = AppSection.Playlists;
        }

        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));
        _ = LoadSelectedPlaylistDetailSafelyAsync(value?.Id);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_isInitialized)
        {
            return;
        }

        IsLoading = true;
        try
        {
            try
            {
                await _databaseInitializer.InitializeAsync(cancellationToken);
                await RefreshPlaylistsAsync(selectedId: null, cancellationToken);
                await Settings.LoadAsync(cancellationToken);
                _isInitialized = true;
            }
            catch (Exception ex)
            {
                ShowError($"初始化本地数据库失败：{ex.Message}");
                return;
            }

            try
            {
                await _downloadJobService.InitializeAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                ShowError($"初始化任务队列失败：{ex.Message}");
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<PlaylistEditorViewModel> CreateEditorViewModelAsync(PlaylistDetailDto? existing = null)
    {
        IReadOnlyList<TemplateDto> templates = [];
        try
        {
            templates = await _templateService.GetTemplatesAsync();
        }
        catch (Exception exception)
        {
            ShowError($"读取模板库失败：{exception.Message}");
        }

        return new PlaylistEditorViewModel(_playlistService, _folderPickerService, existing, templates);
    }

    public TemplateEditorViewModel CreateTemplateEditorViewModel(
        TemplateKind kind,
        TemplateDto? existing = null) =>
        new(_templateService, kind, existing);

    public DownloadJobEditorViewModel CreateDownloadJobEditor(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            throw new InvalidOperationException("没有选中的播放列表。");
        }

        return new DownloadJobEditorViewModel(
            _downloadJobService,
            _downloadFormatService,
            playlist.Id,
            item.ItemId,
            item.Title,
            item.Url);
    }

    public TranscriptionJobEditorViewModel CreateTranscriptionJobEditor(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            throw new InvalidOperationException("没有选中的播放列表。");
        }

        return new TranscriptionJobEditorViewModel(
            _downloadJobService,
            playlist.Id,
            item.ItemId,
            item.Title,
            playlist.WorkingDirectory,
            playlist.SubtitleDirectory,
            item.Code,
            item.ExternalId);
    }

    public EditVideoMetadataViewModel CreateVideoMetadataEditor(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            throw new InvalidOperationException("没有选中的播放列表。");
        }

        return new EditVideoMetadataViewModel(
            _playlistService,
            playlist.Id,
            item.ItemId,
            item.Title,
            item.CustomCode,
            item.CustomPlaceholder);
    }

    public async Task RefreshCurrentPlaylistAsync()
    {
        if (CurrentPlaylist is not { } playlist)
        {
            return;
        }

        try
        {
            await LoadPlaylistDetailAsync(playlist.Id);
        }
        catch (Exception ex)
        {
            ShowError($"刷新播放列表失败：{ex.Message}");
        }
    }

    public async Task SetVideoStatusAsync(PlaylistVideoRowViewModel item, PlaylistItemStatus status)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            return;
        }

        try
        {
            var result = await _playlistService.SetVideoStatusAsync(playlist.Id, item.ItemId, status);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowError(result.ErrorMessage ?? "更改视频状态失败。");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            ShowInfo($"已将“{item.Title}”的状态更改为{(status == PlaylistItemStatus.Completed ? "已完成" : "未下载")}。");
        }
        catch (Exception ex)
        {
            ShowError($"更改视频状态失败：{ex.Message}");
        }
    }

    public async Task RemoveVideoAsync(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            return;
        }

        try
        {
            var result = await _playlistService.RemoveVideoAsync(playlist.Id, item.ItemId);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowError(result.ErrorMessage ?? "移除视频失败。");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            await RefreshPlaylistsAsync(playlist.Id);
            ShowInfo($"已从播放列表移除“{item.Title}”（未删除磁盘文件）。");
        }
        catch (Exception ex)
        {
            ShowError($"移除视频失败：{ex.Message}");
        }
    }

    public async Task RefreshPlaylistsAsync(Guid? selectedId, CancellationToken cancellationToken = default)
    {
        var summaries = await _playlistService.GetPlaylistsAsync(cancellationToken);

        Playlists.Clear();
        foreach (var summary in summaries)
        {
            Playlists.Add(new PlaylistListItemViewModel(summary));
        }

        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));

        var target = selectedId.HasValue
            ? Playlists.FirstOrDefault(p => p.Id == selectedId.Value)
            : null;

        if (target is null)
        {
            SelectedPlaylistItem = null;
            ApplyPlaylistDetail(null);
            return;
        }

        if (ReferenceEquals(SelectedPlaylistItem, target))
        {
            await LoadPlaylistDetailAsync(target.Id, cancellationToken);
        }
        else
        {
            SelectedPlaylistItem = target;
        }
    }

    public async Task<PlaylistDetailDto?> GetPlaylistDetailForEditAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _playlistService.GetPlaylistDetailAsync(id, cancellationToken);
        }
        catch (Exception ex)
        {
            ShowError($"读取播放列表详情失败：{ex.Message}");
            return null;
        }
    }

    public async Task DeletePlaylistAsync(Guid id, string name, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _playlistService.DeletePlaylistAsync(id, cancellationToken);
            if (!result.IsSuccess)
            {
                ShowError(result.ErrorMessage ?? "删除播放列表失败。");
                return;
            }

            await RefreshPlaylistsAsync(selectedId: null, cancellationToken);
            ShowInfo($"已删除播放列表“{name}”的数据库记录（未删除磁盘文件）。");
        }
        catch (Exception ex)
        {
            ShowError($"删除播放列表失败：{ex.Message}");
        }
    }

    public void ShowInfo(string message)
    {
        ShowStatus(message, isError: false);
    }

    public void ShowError(string message)
    {
        ShowStatus(message, isError: true);
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
        IsStatusOpen = true;

        _statusDismissal?.Cancel();
        var dismissal = new CancellationTokenSource();
        _statusDismissal = dismissal;
        _ = DismissStatusAfterDelayAsync(
            dismissal,
            isError ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(4));
    }

    private async Task DismissStatusAfterDelayAsync(CancellationTokenSource dismissal, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, dismissal.Token);
            if (!dismissal.IsCancellationRequested)
            {
                IsStatusOpen = false;
            }
        }
        catch (OperationCanceledException) when (dismissal.IsCancellationRequested)
        {
            // Replaced by a newer notification or dismissed by the user.
        }
        finally
        {
            if (ReferenceEquals(_statusDismissal, dismissal))
            {
                _statusDismissal = null;
            }

            dismissal.Dispose();
        }
    }

    [RelayCommand]
    private async Task NavigateToLogsAsync()
    {
        ActiveSection = AppSection.Logs;
        await LoadJobsAsync();
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        ActiveSection = AppSection.Settings;
    }

    [RelayCommand]
    private async Task NavigateToTemplatesAsync()
    {
        ActiveSection = AppSection.Templates;
        await LoadTemplatesAsync();
    }

    [RelayCommand]
    private async Task RefreshTemplatesAsync()
    {
        await LoadTemplatesAsync();
    }

    public async Task LoadTemplatesAsync(CancellationToken cancellationToken = default)
    {
        IsLoadingTemplates = true;
        try
        {
            var templates = await _templateService.GetTemplatesAsync(cancellationToken: cancellationToken);
            Templates.Clear();
            foreach (var template in templates)
            {
                Templates.Add(new TemplateListItemViewModel(template));
            }
        }
        catch (Exception exception)
        {
            ShowError($"读取模板库失败：{exception.Message}");
        }
        finally
        {
            IsLoadingTemplates = false;
            OnPropertyChanged(nameof(ShowEmptyTemplatesState));
        }
    }

    public async Task DeleteTemplateAsync(TemplateListItemViewModel item)
    {
        try
        {
            var result = await _templateService.DeleteTemplateAsync(item.Id);
            if (result.IsSuccess)
            {
                ShowInfo($"已删除模板“{item.Name}”。");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "删除模板失败。");
            }

            await LoadTemplatesAsync();
        }
        catch (Exception exception)
        {
            ShowError($"删除模板失败：{exception.Message}");
        }
    }

    public bool SelectPlaylist(Guid id)
    {
        var target = Playlists.FirstOrDefault(p => p.Id == id);
        if (target is null)
        {
            return false;
        }

        if (ReferenceEquals(SelectedPlaylistItem, target))
        {
            // Re-selecting the playlist that is already selected does not raise
            // OnSelectedPlaylistItemChanged, so switch back from Settings/Logs explicitly.
            ActiveSection = AppSection.Playlists;
        }
        else
        {
            SelectedPlaylistItem = target;
        }

        return true;
    }

    public void ShowAllPlaylists()
    {
        SelectedPlaylistItem = null;
        ActiveSection = AppSection.Playlists;
        ApplyPlaylistDetail(null);
    }

    [RelayCommand]
    private void DismissStatus()
    {
        _statusDismissal?.Cancel();
        IsStatusOpen = false;
    }

    private void OnSettingsNotificationRequested(string message, bool isError)
    {
        if (isError)
        {
            ShowError(message);
        }
        else
        {
            ShowInfo(message);
        }
    }

    [RelayCommand]
    private async Task RefreshJobsAsync()
    {
        await LoadJobsAsync();
    }

    private async Task LoadJobsAsync()
    {
        IsLoadingJobs = true;
        try
        {
            var summaries = await _downloadJobService.GetRecentJobsAsync(100);
            var stepsByJob = summaries.Count == 0
                ? new Dictionary<Guid, List<JobStepSummary>>()
                : (await _downloadJobService.GetJobStepsAsync(summaries.Select(summary => summary.Id).ToList()))
                    .GroupBy(step => step.JobId)
                    .ToDictionary(group => group.Key, group => group.ToList());
            Jobs.Clear();
            foreach (var summary in summaries)
            {
                Jobs.Add(new JobListItemViewModel(
                    summary,
                    stepsByJob.GetValueOrDefault(summary.Id)));
            }
        }
        catch (Exception exception)
        {
            ShowError($"读取任务历史失败：{exception.Message}");
        }
        finally
        {
            IsLoadingJobs = false;
            OnPropertyChanged(nameof(ShowEmptyJobsState));
        }
    }

    public async Task CancelJobAsync(JobListItemViewModel job)
    {
        try
        {
            var result = await _downloadJobService.CancelJobAsync(job.Id);
            if (result.IsSuccess)
            {
                ShowInfo(job.StatusText == "排队中" ? "已取消排队中的任务。" : "正在取消下载任务…");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "取消任务失败。");
            }

            await LoadJobsAsync();
            if (CurrentPlaylist is not null)
            {
                await RefreshCurrentPlaylistAsync();
            }
        }
        catch (Exception exception)
        {
            ShowError($"取消任务失败：{exception.Message}");
        }
    }

    public async Task RetryJobAsync(JobListItemViewModel job)
    {
        try
        {
            var result = await _downloadJobService.RetryJobAsync(job.Id);
            if (result.IsSuccess)
            {
                var taskLabel = job.Kind == JobKind.Transcription ? "转录" : "下载";
                ShowInfo($"已重新排队{taskLabel}任务（第 {result.AttemptNumber} 次尝试）。");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "重试任务失败。");
            }

            await LoadJobsAsync();
            if (CurrentPlaylist is not null)
            {
                await RefreshCurrentPlaylistAsync();
            }
        }
        catch (Exception exception)
        {
            ShowError($"重试任务失败：{exception.Message}");
        }
    }

    public async Task DeleteJobAsync(JobListItemViewModel job)
    {
        try
        {
            var result = await _downloadJobService.DeleteJobAsync(job.Id);
            if (result.IsSuccess)
            {
                ShowInfo("已删除任务记录及其日志文件。");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "删除任务失败。");
            }

            await LoadJobsAsync();
        }
        catch (Exception exception)
        {
            ShowError($"删除任务失败：{exception.Message}");
        }
    }

    public JobLogViewModel CreateJobLogViewModel(Guid jobId, string logPath, string dialogTitle) =>
        new(_jobLogReader, _fileLauncher, _downloadJobService, jobId, logPath, dialogTitle);

    [RelayCommand(CanExecute = nameof(CanSyncCurrentPlaylist))]
    private async Task SyncCurrentPlaylistAsync()
    {
        if (CurrentPlaylist is not { } playlist)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _syncCancellation = cancellation;
        IsSyncing = true;
        try
        {
            var result = await _playlistSyncService.SyncPlaylistAsync(playlist.Id, cancellation.Token);
            if (!result.IsSuccess)
            {
                ShowError(result.ErrorMessage ?? "同步播放列表失败。");
                return;
            }

            await RefreshPlaylistsAsync(playlist.Id);
            var message = result.AddedCount > 0
                ? $"同步完成，新增 {result.AddedCount} 个视频，共 {result.TotalItemCount} 个视频。"
                : $"同步完成，没有新增视频，共 {result.TotalItemCount} 个视频。";
            if (!string.IsNullOrWhiteSpace(result.WarningMessage))
            {
                message = $"{message} {result.WarningMessage}";
            }

            ShowInfo(message);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ShowInfo("已取消同步。");
        }
        catch (Exception exception)
        {
            ShowError($"同步播放列表失败：{exception.Message}");
        }
        finally
        {
            if (ReferenceEquals(_syncCancellation, cancellation))
            {
                _syncCancellation = null;
            }

            IsSyncing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelSync))]
    private void CancelSync()
    {
        _syncCancellation?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanOpenWorkingDirectory))]
    private async Task OpenWorkingDirectoryAsync()
    {
        if (CurrentPlaylist?.WorkingDirectory is not { } path)
        {
            return;
        }

        var (success, error) = await _folderLauncher.OpenFolderAsync(path);
        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            ShowError(error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSubtitleDirectory))]
    private async Task OpenSubtitleDirectoryAsync()
    {
        if (CurrentPlaylist?.SubtitleDirectory is not { } path)
        {
            return;
        }

        var (success, error) = await _folderLauncher.OpenFolderAsync(path);
        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            ShowError(error);
        }
    }

    public async Task OpenVideoAssetAsync(PlaylistVideoRowViewModel item, VideoAssetKind kind)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            return;
        }

        var result = await _videoAssetOpenService.OpenAsync(
            new VideoAssetOpenRequest(
                kind,
                playlist.WorkingDirectory,
                playlist.SubtitleDirectory,
                item.ExternalId,
                item.Code));
        if (!result.IsSuccess && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            ShowError(result.ErrorMessage);
        }
    }

    private async Task LoadSelectedPlaylistDetailSafelyAsync(Guid? id)
    {
        if (!id.HasValue)
        {
            ApplyPlaylistDetail(null);
            return;
        }

        try
        {
            var detail = await _playlistService.GetPlaylistDetailAsync(id.Value);
            if (SelectedPlaylistItem?.Id == id.Value)
            {
                ApplyPlaylistDetail(detail);
            }
        }
        catch (Exception ex)
        {
            ShowError($"加载播放列表失败：{ex.Message}");
        }
    }

    private async Task LoadPlaylistDetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var detail = await _playlistService.GetPlaylistDetailAsync(id, cancellationToken);
        if (SelectedPlaylistItem?.Id == id)
        {
            ApplyPlaylistDetail(detail);
        }
    }

    public void ApplyPlaylistDetail(PlaylistDetailDto? detail)
    {
        CurrentPlaylist = detail;
        CurrentVideos.Clear();

        if (detail is not null)
        {
            foreach (var item in detail.Items)
            {
                CurrentVideos.Add(new PlaylistVideoRowViewModel(item));
            }
        }

        OnPropertyChanged(nameof(ShowNoVideosState));
    }

    public VideoDescriptionRenderResult RenderGeneratedDescription(PlaylistVideoRowViewModel item)
    {
        return VideoDescriptionTemplateRenderer.Render(
            CurrentPlaylist?.DescriptionTemplate,
            item.Title,
            item.Url,
            item.PublishedDate,
            item.CustomPlaceholder);
    }

    public async Task RefreshVideoMetadataAsync(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist || item.IsRefreshingMetadata)
        {
            return;
        }

        item.IsRefreshingMetadata = true;
        try
        {
            var result = await _videoMetadataService.RefreshVideoMetadataAsync(playlist.Id, item.ItemId);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowError(result.ErrorMessage ?? "重新获取视频数据失败。");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            ShowInfo($"已重新获取“{item.Title}”的视频数据。");
        }
        catch (Exception exception)
        {
            ShowError($"重新获取视频数据失败：{exception.Message}");
        }
        finally
        {
            item.IsRefreshingMetadata = false;
        }
    }

    private void OnDownloadJobsPlaylistChanged(Guid playlistId)
    {
        var dispatcher = _dispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }

        if (!dispatcher.TryEnqueue(async () =>
            {
                if (CurrentPlaylist?.Id == playlistId)
                {
                    try
                    {
                        await LoadPlaylistDetailAsync(playlistId);
                    }
                    catch (Exception ex)
                    {
                        ShowError($"刷新下载任务状态失败：{ex.Message}");
                    }
                }

                if (IsLogsSectionVisible)
                {
                    await LoadJobsAsync();
                }
            }))
        {
            System.Diagnostics.Debug.WriteLine($"Unable to enqueue task refresh for playlist {playlistId}.");
        }
    }

    private static string FormatRelativeSyncTime(DateTimeOffset timestampUtc)
    {
        var elapsed = DateTimeOffset.UtcNow - timestampUtc;
        if (elapsed.TotalMinutes < 1)
        {
            return "刚刚";
        }

        if (elapsed.TotalHours < 1)
        {
            return $"{(int)elapsed.TotalMinutes} 分钟前";
        }

        if (elapsed.TotalDays < 1)
        {
            return $"{(int)elapsed.TotalHours} 小时前";
        }

        return $"{(int)elapsed.TotalDays} 天前";
    }
}
