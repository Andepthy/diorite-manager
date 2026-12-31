using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed partial class JobListItemViewModel : ObservableObject
{
    private string _stepsSummary = string.Empty;
    private int? _exitCode;

    public JobListItemViewModel(DownloadJobSummary summary, IReadOnlyList<JobStepSummary> steps)
    {
        Id = summary.Id;
        Apply(summary, steps);
    }

    public Guid Id { get; }

    [ObservableProperty]
    public partial string VideoTitle { get; set; }

    [ObservableProperty]
    public partial string CreatedText { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial string EtaText { get; set; }

    [ObservableProperty]
    public partial string ProgressDetailText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorSummary { get; set; }

    [ObservableProperty]
    public partial string WarningSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? LogPath { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    public partial bool CanRetry { get; set; }

    [ObservableProperty]
    public partial bool CanDelete { get; set; }

    [ObservableProperty]
    public partial bool IsCompleted { get; set; }

    [ObservableProperty]
    public partial bool IsInProgress { get; set; }

    [ObservableProperty]
    public partial bool IsFailure { get; set; }

    [ObservableProperty]
    public partial bool HasLog { get; set; }

    public string MetadataText => string.IsNullOrEmpty(_stepsSummary)
        ? CreatedText
        : $"{_stepsSummary} · {CreatedText}";
    public string StatusAutomationText => _exitCode.HasValue
        ? $"状态：{StatusText}，退出码 {_exitCode.Value}"
        : $"状态：{StatusText}";

    public bool HasEta => !string.IsNullOrWhiteSpace(EtaText);
    public bool HasProgressDetail => !string.IsNullOrWhiteSpace(ProgressDetailText);
    public bool HasErrorSummary => !string.IsNullOrWhiteSpace(ErrorSummary);
    public bool HasWarningSummary => !string.IsNullOrWhiteSpace(WarningSummary);

    public void Apply(DownloadJobSummary summary, IReadOnlyList<JobStepSummary> steps)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(steps);
        if (summary.Id != Id)
        {
            throw new ArgumentException("Job summary ID does not match this item.", nameof(summary));
        }

        var orderedSteps = steps.OrderBy(step => step.Sequence).ToList();
        var activeStep = orderedSteps.FirstOrDefault(step => step.Status == JobStepStatus.Running)
            ?? orderedSteps.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
        VideoTitle = string.IsNullOrWhiteSpace(summary.VideoTitle) ? "(未知标题)" : summary.VideoTitle;
        CreatedText = summary.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        StatusText = FormatStatus(summary, activeStep);
        ProgressValue = summary.ProgressPercent ?? 0;
        ShowProgress = summary.Status is DownloadJobStatus.Running or DownloadJobStatus.CancelRequested &&
                       summary.ProgressPercent.HasValue &&
                       activeStep?.StepType is JobStepType.Download or JobStepType.Transcribe;
        EtaText = summary.EtaText is { Length: > 0 } eta ? $"剩余 {eta}" : string.Empty;
        ProgressDetailText = FormatProgressDetail(summary);
        ErrorSummary = summary.ErrorSummary ?? string.Empty;
        WarningSummary = string.Join(
            " ",
            orderedSteps
                .Where(step => step.Status == JobStepStatus.SucceededWithWarning &&
                               !string.IsNullOrWhiteSpace(step.ErrorSummary))
                .Select(step => step.ErrorSummary!.Trim())
                .Distinct());
        LogPath = summary.LogPath;
        CanCancel = summary.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or DownloadJobStatus.Running;
        CanRetry = summary.Status is DownloadJobStatus.Failed or DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted;
        CanDelete = summary.Status is DownloadJobStatus.Completed or DownloadJobStatus.Failed or
            DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted;
        IsCompleted = summary.Status == DownloadJobStatus.Completed;
        IsInProgress = summary.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
            DownloadJobStatus.Running or DownloadJobStatus.CancelRequested;
        IsFailure = !IsCompleted && !IsInProgress;
        HasLog = !string.IsNullOrWhiteSpace(summary.LogPath);
        _exitCode = summary.ExitCode;

        _stepsSummary = string.Join(
            "、",
            orderedSteps.Select(step => FormatStepTitle(step.StepType)).Distinct());

        OnPropertyChanged(nameof(MetadataText));
        OnPropertyChanged(nameof(StatusAutomationText));
        OnPropertyChanged(nameof(HasEta));
        OnPropertyChanged(nameof(HasProgressDetail));
        OnPropertyChanged(nameof(HasErrorSummary));
        OnPropertyChanged(nameof(HasWarningSummary));
    }

    public override string ToString() => $"{VideoTitle}，{StatusText}";

    private static string FormatStatus(DownloadJobSummary summary, JobStepSummary? activeStep) => summary.Status switch
    {
        DownloadJobStatus.Pending or DownloadJobStatus.Queued => "排队中",
        DownloadJobStatus.Running when activeStep is { Status: JobStepStatus.Queued } =>
            $"等待{FormatStepTitle(activeStep.StepType)}",
        DownloadJobStatus.Running when activeStep?.StepType == JobStepType.Download =>
            summary.ProgressPercent.HasValue
            ? $"下载中 ({summary.ProgressPercent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)"
            : "下载中",
        DownloadJobStatus.Running when activeStep?.StepType == JobStepType.Translate => "翻译中",
        DownloadJobStatus.Running when activeStep?.StepType == JobStepType.Transcribe =>
            summary.ProgressPercent.HasValue
            ? $"转录中 ({summary.ProgressPercent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)"
            : "转录中",
        DownloadJobStatus.Running => "运行中",
        DownloadJobStatus.CancelRequested => "正在取消…",
        DownloadJobStatus.Completed => "已完成",
        DownloadJobStatus.Failed => "失败",
        DownloadJobStatus.Cancelled => "已取消",
        DownloadJobStatus.Interrupted => "已中断",
        _ => summary.Status.ToString()
    };

    private static string FormatProgressDetail(DownloadJobSummary summary)
    {
        if (summary.VideoProgressPercent is not { } video || summary.AudioProgressPercent is not { } audio)
        {
            return string.Empty;
        }

        return $"视频 {video.ToString("0.0", CultureInfo.InvariantCulture)}% · 音频 {audio.ToString("0.0", CultureInfo.InvariantCulture)}%";
    }

    private static string FormatStepTitle(JobStepType stepType) => stepType switch
    {
        JobStepType.Download => "下载",
        JobStepType.Transcribe => "转录",
        JobStepType.Translate => "翻译",
        _ => stepType.ToString()
    };
}
