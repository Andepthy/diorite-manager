using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Transcription;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed partial class TranscriptionJobEditorViewModel : ObservableObject
{
    private readonly IDownloadJobService _downloadJobService;
    private readonly Guid _playlistId;
    private readonly Guid _playlistItemId;
    private readonly string? _preflightError;

    public string VideoTitle { get; }
    public string SourceSummary { get; }
    public string OutputSummary { get; }
    public string WorkflowSummaryText { get; } =
        "large-v3-turbo · CUDA · float16 · 英语（en）· sentence · beam 5 / best_of 5 · temperature 0";

    [ObservableProperty]
    public partial bool VadFilter { get; set; } = true;

    [ObservableProperty]
    public partial bool UseBatched { get; set; } = true;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public Guid? CreatedJobId { get; private set; }

    public TranscriptionJobEditorViewModel(
        IDownloadJobService downloadJobService,
        Guid playlistId,
        Guid playlistItemId,
        string videoTitle,
        string? workingDirectory,
        string? subtitleDirectory,
        string? code,
        string? externalId)
    {
        _downloadJobService = downloadJobService;
        _playlistId = playlistId;
        _playlistItemId = playlistItemId;
        VideoTitle = videoTitle;
        SourceSummary = "尚未找到已下载的媒体文件。";
        OutputSummary = "尚未确定字幕输出路径。";
        try
        {
            var source = TranscriptionFiles.FindSourceVideo(workingDirectory, externalId);
            if (source is null)
            {
                _preflightError = "未找到可转录的本地媒体文件。请先完成该视频的下载。";
                return;
            }

            SourceSummary = $"源文件：{Path.GetFileName(source)}";
            var outputPath = TranscriptionFiles.GetEnglishSubtitlePath(subtitleDirectory, code);
            OutputSummary = File.Exists(outputPath)
                ? $"输出：{Path.GetFileName(outputPath)}（已存在，任务将跳过转录）"
                : $"输出：{outputPath}";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _preflightError = exception.Message;
        }
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        if (_preflightError is not null)
        {
            ErrorMessage = _preflightError;
            return false;
        }

        try
        {
            var result = await _downloadJobService.CreateTranscriptionJobAsync(
                _playlistId,
                _playlistItemId,
                new TranscriptionJobOptions(VadFilter, UseBatched),
                cancellationToken);
            if (!result.IsSuccess)
            {
                ErrorMessage = result.ErrorMessage ?? "创建转录任务失败。";
                return false;
            }

            CreatedJobId = result.JobId;
            return true;
        }
        catch (Exception exception)
        {
            ErrorMessage = $"创建转录任务失败：{exception.Message}";
            return false;
        }
    }
}
