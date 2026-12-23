using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Jobs;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed partial class JobLogViewModel : ObservableObject
{
    private readonly IJobLogReader _logReader;
    private readonly IFileLauncher _fileLauncher;
    private readonly IDownloadJobService _downloadJobService;
    private readonly Guid _jobId;
    private bool _hasLoaded;
    private bool _isRefreshing;

    public JobLogViewModel(
        IJobLogReader logReader,
        IFileLauncher fileLauncher,
        IDownloadJobService downloadJobService,
        Guid jobId,
        string logPath,
        string dialogTitle)
    {
        _logReader = logReader;
        _fileLauncher = fileLauncher;
        _downloadJobService = downloadJobService;
        _jobId = jobId;
        LogPath = logPath;
        DialogTitle = dialogTitle;
    }

    public string LogPath { get; }
    public string DialogTitle { get; }

    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLive { get; set; }

    [ObservableProperty]
    public partial bool CanOpenFile { get; set; }

    [ObservableProperty]
    public partial string ReadErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActionErrorMessage { get; set; } = string.Empty;

    public string ErrorMessage => !string.IsNullOrEmpty(ReadErrorMessage)
        ? ReadErrorMessage
        : ActionErrorMessage;

    public bool HasError => ErrorMessage.Length > 0;
    public bool HasLogText => LogText.Length > 0;
    public bool ShowEmptyHint => !IsLoading && !HasError && !HasLogText;
    public bool ShowLiveNotice => IsLive;

    partial void OnLogTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasLogText));
        OnPropertyChanged(nameof(ShowEmptyHint));
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyHint));
    partial void OnIsLiveChanged(bool value) => OnPropertyChanged(nameof(ShowLiveNotice));

    partial void OnReadErrorMessageChanged(string value) => NotifyErrorProperties();
    partial void OnActionErrorMessageChanged(string value) => NotifyErrorProperties();

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        IsLoading = !_hasLoaded;
        try
        {
            var readResult = await _logReader.ReadTailAsync(LogPath, cancellationToken: cancellationToken);
            if (readResult.IsSuccess)
            {
                LogText = readResult.Text;
                ReadErrorMessage = string.Empty;
                CanOpenFile = true;
            }
            else
            {
                if (readResult.IsMissing)
                {
                    LogText = string.Empty;
                }

                ReadErrorMessage = readResult.ErrorMessage ?? "读取任务日志失败。";
                CanOpenFile = false;
            }

            try
            {
                var job = await _downloadJobService.GetJobAsync(_jobId, cancellationToken);
                IsLive = job?.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
                    DownloadJobStatus.Running or DownloadJobStatus.CancelRequested;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Unable to query task state while viewing its log: {exception}");
                IsLive = false;
            }

            _hasLoaded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The dialog was closed while a refresh was in flight.
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to refresh task log: {exception}");
            ReadErrorMessage = $"读取任务日志失败：{exception.Message}";
            CanOpenFile = false;
        }
        finally
        {
            IsLoading = false;
            _isRefreshing = false;
        }
    }

    public async Task OpenFileAsync(CancellationToken cancellationToken = default)
    {
        ActionErrorMessage = string.Empty;
        try
        {
            var result = await _fileLauncher.OpenFileAsync(LogPath, cancellationToken);
            if (!result.Success)
            {
                ActionErrorMessage = result.ErrorMessage ?? "打开日志文件失败。";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The dialog was closed while the shell was being asked to open the file.
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to open task log file: {exception}");
            ActionErrorMessage = $"打开日志文件失败：{exception.Message}";
        }
    }

    private void NotifyErrorProperties()
    {
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowEmptyHint));
    }
}
