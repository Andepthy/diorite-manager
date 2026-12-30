using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Backups;
using DioriteManager.Application.Collections;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Playlists;
using DioriteManager.Application.Synchronization;
using DioriteManager.Application.Transcription;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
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
    TextTools = 3
}

/// <summary>
/// Severity of the transient in-app notification shown in the window InfoBar.
/// </summary>
public enum StatusNotificationSeverity
{
    Success = 0,
    Informational = 1,
    Error = 2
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
    private readonly IJobLogReader _jobLogReader;
    private readonly IFileLauncher _fileLauncher;
    private readonly IFilePickerService _filePickerService;
    private readonly IAppBackupService _appBackupService;
    private readonly DatabaseInitializer _databaseInitializer;
    private readonly DispatcherQueue? _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

    private bool _isInitialized;
    private readonly PlaylistSyncTracker _syncTracker = new();
    private CancellationTokenSource? _statusDismissal;
    private CancellationTokenSource? _metadataPrefetchCancellation;
    private Task? _metadataPrefetchTask;
    private Guid? _metadataPrefetchPlaylistId;

    public SettingsViewModel Settings { get; }

    public TextToolsViewModel TextTools { get; }

    public ObservableCollection<PlaylistListItemViewModel> Playlists { get; } = [];

    public ObservableCollection<PlaylistVideoRowViewModel> CurrentVideos { get; } = [];

    public ObservableCollection<JobListItemViewModel> Jobs { get; } = [];

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingJobs { get; set; }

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
    public partial StatusNotificationSeverity StatusSeverity { get; set; } = StatusNotificationSeverity.Success;

    [ObservableProperty]
    public partial bool IsStatusOpen { get; set; }

    [ObservableProperty]
    public partial bool IsPlaylistGridView { get; set; } = true;

    [ObservableProperty]
    public partial bool IsBackupBusy { get; set; }

    public bool CanRunBackup => !IsBackupBusy;

    public bool IsContentVisible => !IsLoading;

    public bool IsPlaylistListView => !IsPlaylistGridView;

    public bool IsPlaylistsSectionVisible => ActiveSection == AppSection.Playlists;
    public bool IsLogsSectionVisible => ActiveSection == AppSection.Logs;
    public bool IsSettingsSectionVisible => ActiveSection == AppSection.Settings;
    public bool IsTextToolsSectionVisible => ActiveSection == AppSection.TextTools;

    public bool ShowPlaylistsOverviewState =>
        ActiveSection == AppSection.Playlists && SelectedPlaylistItem is null && !IsLoading;

    public bool ShowEmptyPlaylistsState => ShowPlaylistsOverviewState && Playlists.Count == 0;

    public bool ShowPlaylistDetailState =>
        ActiveSection == AppSection.Playlists && CurrentPlaylist is not null;

    public bool ShowNoVideosState =>
        CurrentPlaylist is not null && CurrentVideos.Count == 0;

    public bool ShowEmptyJobsState =>
        ActiveSection == AppSection.Logs && !IsLoadingJobs && Jobs.Count == 0;

    public string CurrentPlaylistTitle => CurrentPlaylist?.Name ?? string.Empty;

    public string CurrentPlaylistVideoCountBadge =>
        CurrentPlaylist is null ? string.Empty : $"{CurrentPlaylist.Items.Count} 个视频";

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

            return $"上次同步时间：{syncText}";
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

    /// <summary>
    /// Whether the playlist currently shown in the detail view is syncing. Sync state is
    /// tracked per playlist so switching playlists never shows another playlist's busy state.
    /// </summary>
    public bool IsSyncing =>
        SelectedPlaylistItem is { } selected && _syncTracker.IsSyncing(selected.Id);

    public bool CanSyncCurrentPlaylist =>
        CurrentPlaylist is not null &&
        !IsSyncing &&
        SelectedPlaylistItem?.Id == CurrentPlaylist.Id &&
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
        IJobLogReader jobLogReader,
        IFileLauncher fileLauncher,
        IFolderPickerService folderPickerService,
        IFilePickerService filePickerService,
        IFolderLauncher folderLauncher,
        IAppBackupService appBackupService,
        DatabaseInitializer databaseInitializer,
        SettingsViewModel settings,
        TextToolsViewModel textTools)
    {
        _playlistService = playlistService;
        _playlistSyncService = playlistSyncService;
        _downloadFormatService = downloadFormatService;
        _downloadJobService = downloadJobService;
        _videoMetadataService = videoMetadataService;
        _videoAssetOpenService = videoAssetOpenService;
        _jobLogReader = jobLogReader;
        _fileLauncher = fileLauncher;
        _folderPickerService = folderPickerService;
        _filePickerService = filePickerService;
        _folderLauncher = folderLauncher;
        _appBackupService = appBackupService;
        _databaseInitializer = databaseInitializer;
        Settings = settings;
        TextTools = textTools;
        Settings.ErrorNotificationRequested += ShowError;
        TextTools.NotificationRequested += (message, severity) => ShowStatus(message, severity);
        _downloadJobService.PlaylistChanged += OnDownloadJobsPlaylistChanged;
    }

    partial void OnIsBackupBusyChanged(bool value) => OnPropertyChanged(nameof(CanRunBackup));

    partial void OnActiveSectionChanged(AppSection value)
    {
        OnPropertyChanged(nameof(IsPlaylistsSectionVisible));
        OnPropertyChanged(nameof(IsLogsSectionVisible));
        OnPropertyChanged(nameof(IsSettingsSectionVisible));
        OnPropertyChanged(nameof(IsTextToolsSectionVisible));
        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));
        OnPropertyChanged(nameof(ShowPlaylistDetailState));
        OnPropertyChanged(nameof(ShowEmptyJobsState));
    }

    partial void OnIsLoadingJobsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyJobsState));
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

    private void NotifySyncStateChanged()
    {
        OnPropertyChanged(nameof(IsSyncing));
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
        OnPropertyChanged(nameof(CurrentPlaylistVideoCountBadge));
        OnPropertyChanged(nameof(CurrentPlaylistMetadata));
        OnPropertyChanged(nameof(CanOpenWorkingDirectory));
        OnPropertyChanged(nameof(CanOpenSubtitleDirectory));
        OnPropertyChanged(nameof(WorkingDirectoryToolTip));
        OnPropertyChanged(nameof(SubtitleDirectoryToolTip));
        OnPropertyChanged(nameof(CurrentPlaylistThumbnail));
        OnPropertyChanged(nameof(ShowThumbnailPlaceholder));
        OnPropertyChanged(nameof(CanSyncCurrentPlaylist));
        OnPropertyChanged(nameof(CanCancelSync));
        OnPropertyChanged(nameof(SyncButtonToolTip));
        OpenWorkingDirectoryCommand.NotifyCanExecuteChanged();
        OpenSubtitleDirectoryCommand.NotifyCanExecuteChanged();
        SyncCurrentPlaylistCommand.NotifyCanExecuteChanged();
        CancelSyncCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedPlaylistItemChanged(PlaylistListItemViewModel? value)
    {
        if (value?.Id != _metadataPrefetchPlaylistId)
        {
            CancelMetadataPrefetch();
        }

        if (value is not null && ActiveSection != AppSection.Playlists)
        {
            ActiveSection = AppSection.Playlists;
        }

        OnPropertyChanged(nameof(ShowPlaylistsOverviewState));
        OnPropertyChanged(nameof(ShowEmptyPlaylistsState));
        NotifySyncStateChanged();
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
                ShowError($"数据库初始化失败：{ex.Message}");
                return;
            }

            try
            {
                await _downloadJobService.InitializeAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                ShowError($"任务队列初始化失败：{ex.Message}");
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    public BackupExportViewModel CreateBackupExportViewModel() => new(Playlists);

    public async Task ExportBackupAsync(BackupSelection selection)
    {
        if (IsBackupBusy)
        {
            return;
        }

        IsBackupBusy = true;
        try
        {
            var path = await _filePickerService.PickBackupFileForSaveAsync(
                $"DioriteManager-backup-{DateTime.Now:yyyyMMdd-HHmmss}");
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _appBackupService.ExportAsync(path, selection);
            if (!result.IsSuccess)
            {
                ShowError(result.ErrorMessage ?? "导出备份失败");
                return;
            }

            var ruleSummary = result.TextReplacementRuleCount > 0
                ? $"、{result.TextReplacementRuleCount} 条替换词条"
                : string.Empty;
            ShowInfo($"已导出 {result.PlaylistCount} 个播放列表、{result.LogFileCount} 个日志{ruleSummary}");
        }
        catch (Exception exception)
        {
            ShowError($"导出备份失败：{exception.Message}");
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    public async Task ImportBackupAsync(
        Func<IReadOnlyList<BackupPlaylistConflict>, Task<bool>>? confirmOverwriteAsync = null)
    {
        if (IsBackupBusy)
        {
            return;
        }

        IsBackupBusy = true;
        try
        {
            var path = await _filePickerService.PickBackupFileForOpenAsync();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _appBackupService.ImportAsync(path);
            if (!result.IsSuccess && result.PlaylistConflicts.Count > 0 && confirmOverwriteAsync is not null)
            {
                if (!await confirmOverwriteAsync(result.PlaylistConflicts))
                {
                    ShowInformational("已取消导入");
                    return;
                }

                result = await _appBackupService.ImportAsync(
                    path,
                    new BackupImportOptions(BackupPlaylistConflictPolicy.Overwrite));
            }

            if (!result.IsSuccess)
            {
                ShowError(result.ErrorMessage ?? "导入备份失败");
                return;
            }

            try
            {
                await RefreshPlaylistsAsync(selectedId: null);
                await LoadJobsAsync();
                if (result.TextReplacementRuleCount > 0)
                {
                    await Settings.LoadAsync();
                }
            }
            catch (Exception exception)
            {
                ShowError($"已导入，但刷新列表失败：{exception.Message}");
                return;
            }

            var summaryParts = new List<string>
            {
                $"{result.PlaylistCount} 个播放列表",
                $"{result.LogFileCount} 个日志"
            };
            if (result.TextReplacementRuleCount > 0)
            {
                summaryParts.Add($"新增 {result.TextReplacementRuleCount} 条替换词条");
            }

            if (result.SkippedTextReplacementRuleCount > 0)
            {
                summaryParts.Add($"跳过 {result.SkippedTextReplacementRuleCount} 条重复词条");
            }

            if (result.OverwrittenPlaylistCount > 0)
            {
                summaryParts.Add($"覆盖 {result.OverwrittenPlaylistCount} 个播放列表");
            }

            ShowInfo($"已导入 {string.Join("、", summaryParts)}");
        }
        catch (Exception exception)
        {
            ShowError($"导入备份失败：{exception.Message}");
        }
        finally
        {
            IsBackupBusy = false;
        }
    }

    public PlaylistEditorViewModel CreateEditorViewModel(PlaylistDetailDto? existing = null)
    {
        return new PlaylistEditorViewModel(_playlistService, _folderPickerService, existing);
    }

    public TaskEditorViewModel CreateTaskEditor(PlaylistVideoRowViewModel item)
    {
        if (CurrentPlaylist is not { } playlist)
        {
            throw new InvalidOperationException("没有选中的播放列表。");
        }

        return new TaskEditorViewModel(
            _downloadJobService,
            _downloadFormatService,
            playlist.Id,
            item.ItemId,
            item.Title,
            item.Url,
            playlist.WorkingDirectory,
            playlist.SubtitleDirectory,
            item.Code,
            item.ExternalId,
            Settings.GetTranslationProfileOptions());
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
                ShowError(result.ErrorMessage ?? "更改视频状态失败");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            ShowInfo($"“{item.Title}”已标记为{(status == PlaylistItemStatus.Completed ? "已完成" : "未下载")}");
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
                ShowError(result.ErrorMessage ?? "移除视频失败");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            await RefreshPlaylistsAsync(playlist.Id);
            ShowInfo($"已移除“{item.Title}”");
        }
        catch (Exception ex)
        {
            ShowError($"移除视频失败：{ex.Message}");
        }
    }

    public async Task RefreshPlaylistsAsync(Guid? selectedId, CancellationToken cancellationToken = default)
    {
        var summaries = await _playlistService.GetPlaylistsAsync(cancellationToken);

        KeyedCollectionReconciler.Reconcile(
            Playlists,
            summaries,
            playlist => playlist.Id,
            summary => summary.Id,
            summary => new PlaylistListItemViewModel(summary),
            (playlist, summary) => playlist.ApplySummary(summary));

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
            await LoadPlaylistDetailAsync(target.Id, cancellationToken, prefetchMetadata: true);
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
            ShowError($"读取播放列表失败：{ex.Message}");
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
                ShowError(result.ErrorMessage ?? "删除播放列表失败");
                return;
            }

            await RefreshPlaylistsAsync(selectedId: null, cancellationToken);
            ShowInfo($"已删除“{name}”");
        }
        catch (Exception ex)
        {
            ShowError($"删除播放列表失败：{ex.Message}");
        }
    }

    public void ShowInfo(string message)
    {
        ShowStatus(message, StatusNotificationSeverity.Success);
    }

    /// <summary>
    /// Shows a neutral notification for outcomes that are neither a success nor a failure,
    /// such as a user-cancelled operation or an in-progress notice.
    /// </summary>
    public void ShowInformational(string message)
    {
        ShowStatus(message, StatusNotificationSeverity.Informational);
    }

    public void ShowError(string message)
    {
        ShowStatus(message, StatusNotificationSeverity.Error);
    }

    private void ShowStatus(string message, StatusNotificationSeverity severity)
    {
        StatusMessage = message;
        StatusSeverity = severity;
        IsStatusOpen = true;

        _statusDismissal?.Cancel();
        var dismissal = new CancellationTokenSource();
        _statusDismissal = dismissal;
        _ = DismissStatusAfterDelayAsync(
            dismissal,
            severity == StatusNotificationSeverity.Error
                ? TimeSpan.FromSeconds(6)
                : TimeSpan.FromSeconds(4));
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
        await LoadJobsAsync(showLoadingIndicator: true);
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        ActiveSection = AppSection.Settings;
    }

    [RelayCommand]
    private void NavigateToTextTools()
    {
        ActiveSection = AppSection.TextTools;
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

    private async Task LoadJobsAsync(bool showLoadingIndicator = false)
    {
        var showLoadingOverlay = showLoadingIndicator && Jobs.Count == 0;
        if (showLoadingOverlay)
        {
            IsLoadingJobs = true;
        }

        try
        {
            var summaries = await _downloadJobService.GetRecentJobsAsync(100);
            var stepsByJob = summaries.Count == 0
                ? new Dictionary<Guid, List<JobStepSummary>>()
                : (await _downloadJobService.GetJobStepsAsync(summaries.Select(summary => summary.Id).ToList()))
                    .GroupBy(step => step.JobId)
                    .ToDictionary(group => group.Key, group => group.ToList());
            var desiredJobs = summaries
                .Select(summary => (
                    summary,
                    steps: stepsByJob.GetValueOrDefault(summary.Id)
                        ?? throw new InvalidOperationException($"任务 {summary.Id} 缺少步骤记录。")))
                .ToList();
            KeyedCollectionReconciler.Reconcile(
                Jobs,
                desiredJobs,
                job => job.Id,
                source => source.summary.Id,
                source => new JobListItemViewModel(source.summary, source.steps),
                (job, source) => job.Apply(source.summary, source.steps));
        }
        catch (Exception exception)
        {
            ShowError($"读取任务失败：{exception.Message}");
        }
        finally
        {
            if (showLoadingOverlay)
            {
                IsLoadingJobs = false;
            }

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
                if (job.StatusText == "排队中")
                {
                    ShowInfo("已取消排队任务");
                }
                else
                {
                    ShowInformational("正在取消任务…");
                }
            }
            else
            {
                ShowError(result.ErrorMessage ?? "取消任务失败");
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
                ShowInfo($"已重新排队（第 {result.AttemptNumber} 次）");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "重试任务失败");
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
                ShowInfo("已删除任务及日志");
            }
            else
            {
                ShowError(result.ErrorMessage ?? "删除任务失败");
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

    [RelayCommand(CanExecute = nameof(CanSyncCurrentPlaylist), AllowConcurrentExecutions = true)]
    private async Task SyncCurrentPlaylistAsync()
    {
        if (CurrentPlaylist is not { } playlist ||
            SelectedPlaylistItem?.Id != playlist.Id ||
            !_syncTracker.TryStart(playlist.Id, out var cancellationToken))
        {
            return;
        }

        NotifySyncStateChanged();
        try
        {
            var result = await _playlistSyncService.SyncPlaylistAsync(playlist.Id, cancellationToken);
            if (!result.IsSuccess)
            {
                ShowError(result.ErrorMessage ?? "同步失败");
                return;
            }

            // Refresh summaries without switching away from the playlist the user is viewing.
            await RefreshPlaylistsAsync(SelectedPlaylistItem?.Id);
            var playlistName = string.IsNullOrWhiteSpace(playlist.Name) ? "播放列表" : $"“{playlist.Name}”";
            var message = result.AddedCount > 0
                ? $"{playlistName}已同步，新增 {result.AddedCount} 个视频（共 {result.TotalItemCount} 个）"
                : $"{playlistName}已同步，共 {result.TotalItemCount} 个视频";
            if (!string.IsNullOrWhiteSpace(result.WarningMessage))
            {
                message = $"{message} {result.WarningMessage}";
            }

            ShowInfo(message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ShowInformational("已取消同步");
        }
        catch (Exception exception)
        {
            ShowError($"同步失败：{exception.Message}");
        }
        finally
        {
            _syncTracker.Complete(playlist.Id);
            NotifySyncStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelSync))]
    private void CancelSync()
    {
        if (SelectedPlaylistItem is { } selected)
        {
            _syncTracker.Cancel(selected.Id);
        }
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
                item.ExternalId ?? string.Empty,
                item.Title,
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
                EnsurePlaylistMetadataPrefetch(detail);
            }
        }
        catch (Exception ex)
        {
            ShowError($"加载播放列表失败：{ex.Message}");
        }
    }

    private async Task LoadPlaylistDetailAsync(
        Guid id,
        CancellationToken cancellationToken = default,
        bool prefetchMetadata = false)
    {
        var detail = await _playlistService.GetPlaylistDetailAsync(id, cancellationToken);
        if (SelectedPlaylistItem?.Id == id)
        {
            ApplyPlaylistDetail(detail);
            if (prefetchMetadata)
            {
                EnsurePlaylistMetadataPrefetch(detail);
            }
        }
    }

    public void ApplyPlaylistDetail(PlaylistDetailDto? detail)
    {
        if (detail is null)
        {
            CurrentPlaylist = null;
        }
        else if (CurrentPlaylist is null || !HasSameHeader(CurrentPlaylist, detail))
        {
            CurrentPlaylist = detail;
        }

        var items = detail?.Items ?? (IReadOnlyList<PlaylistVideoItemDto>)[];
        KeyedCollectionReconciler.Reconcile(
            CurrentVideos,
            items,
            video => video.ItemId,
            item => item.ItemId,
            item => new PlaylistVideoRowViewModel(item),
            (video, item) => video.Apply(item));

        OnPropertyChanged(nameof(ShowNoVideosState));
    }

    private static bool HasSameHeader(PlaylistDetailDto left, PlaylistDetailDto right) =>
        left.Id == right.Id &&
        left.Name == right.Name &&
        left.WorkingDirectory == right.WorkingDirectory &&
        left.SubtitleDirectory == right.SubtitleDirectory &&
        left.SourceUrl == right.SourceUrl &&
        left.DescriptionTemplate == right.DescriptionTemplate &&
        left.TranslationPromptTemplate == right.TranslationPromptTemplate &&
        left.ThumbnailPath == right.ThumbnailPath &&
        left.LastSyncedAtUtc == right.LastSyncedAtUtc &&
        left.Items.Count == right.Items.Count;

    public VideoDescriptionRenderResult RenderGeneratedDescription(PlaylistVideoRowViewModel item)
    {
        return VideoDescriptionTemplateRenderer.Render(
            CurrentPlaylist?.DescriptionTemplate,
            item.Title,
            item.Url,
            item.PublishedDate,
            item.CustomPlaceholder);
    }

    public async Task<bool> EnsureVideoMetadataAsync(PlaylistVideoRowViewModel item)
    {
        if (item.HasDetailsMetadata)
        {
            return true;
        }

        if (CurrentPlaylist is not { } playlist ||
            SelectedPlaylistItem?.Id != playlist.Id ||
            !CurrentVideos.Contains(item))
        {
            ShowError("播放列表已切换，请重新选择视频");
            return false;
        }

        item.IsRefreshingMetadata = true;
        try
        {
            var result = await _videoMetadataService.RefreshVideoMetadataAsync(playlist.Id, item.ItemId);
            if (!result.IsSuccess || result.Value is null)
            {
                ShowError(result.ErrorMessage ?? "获取视频数据失败：无返回结果");
                return false;
            }

            if (SelectedPlaylistItem?.Id != playlist.Id || !CurrentVideos.Contains(item))
            {
                ShowError("播放列表已切换，请重新选择视频");
                return false;
            }

            ApplyPlaylistDetail(result.Value);
            return item.HasDetailsMetadata;
        }
        catch (Exception exception)
        {
            ShowError($"获取视频数据失败：{DescribeException(exception)}");
            return false;
        }
        finally
        {
            item.IsRefreshingMetadata = false;
        }
    }

    private void EnsurePlaylistMetadataPrefetch(PlaylistDetailDto? detail)
    {
        if (detail is null ||
            SelectedPlaylistItem?.Id != detail.Id ||
            !detail.Items.Any(item =>
                item.DetailsUpdatedAtUtc is null &&
                !string.IsNullOrWhiteSpace(item.Url)))
        {
            return;
        }

        if (_metadataPrefetchPlaylistId == detail.Id &&
            _metadataPrefetchTask is { IsCompleted: false })
        {
            return;
        }

        CancelMetadataPrefetch();
        var cancellation = new CancellationTokenSource();
        _metadataPrefetchCancellation = cancellation;
        _metadataPrefetchPlaylistId = detail.Id;
        _metadataPrefetchTask = PrefetchMissingMetadataAsync(detail.Id, cancellation);
    }

    private async Task PrefetchMissingMetadataAsync(
        Guid playlistId,
        CancellationTokenSource cancellation)
    {
        try
        {
            var result = await _videoMetadataService.PopulateMissingMetadataAsync(
                playlistId,
                detail => ApplyPrefetchedMetadata(playlistId, detail),
                cancellation.Token);
            if (result.FailedCount > 0)
            {
                ShowError($"补全视频信息失败：{result.ErrorMessage ?? $"{result.FailedCount} 个视频未获取"}");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The user selected another playlist or returned to the overview.
        }
        catch (Exception exception)
        {
            ShowError($"补全视频信息失败：{exception.Message}");
        }
        finally
        {
            if (ReferenceEquals(_metadataPrefetchCancellation, cancellation))
            {
                _metadataPrefetchCancellation = null;
                _metadataPrefetchTask = null;
                _metadataPrefetchPlaylistId = null;
            }

            cancellation.Dispose();
        }
    }

    private void ApplyPrefetchedMetadata(Guid playlistId, PlaylistDetailDto detail)
    {
        void Apply()
        {
            if (SelectedPlaylistItem?.Id == playlistId && CurrentPlaylist?.Id == playlistId)
            {
                ApplyPlaylistDetail(detail);
            }
        }

        var dispatcher = _dispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            Apply();
        }
        else
        {
            dispatcher.TryEnqueue(Apply);
        }
    }

    private void CancelMetadataPrefetch()
    {
        var cancellation = _metadataPrefetchCancellation;
        _metadataPrefetchCancellation = null;
        _metadataPrefetchTask = null;
        _metadataPrefetchPlaylistId = null;
        cancellation?.Cancel();
    }

    private static string DescribeException(Exception exception)
    {
        if (!string.IsNullOrWhiteSpace(exception.Message))
        {
            return exception.Message;
        }

        return $"{exception.GetType().Name}（HRESULT 0x{exception.HResult:X8}）";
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
                ShowError(result.ErrorMessage ?? "重新获取视频数据失败");
                return;
            }

            ApplyPlaylistDetail(result.Value);
            ShowInfo($"已更新“{item.Title}”的视频数据");
        }
        catch (Exception exception)
        {
            ShowError($"重新获取视频数据失败：{DescribeException(exception)}");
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
                        ShowError($"刷新任务状态失败：{ex.Message}");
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
