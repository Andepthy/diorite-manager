using System.Globalization;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed class JobListItemViewModel
{
    public JobListItemViewModel(DownloadJobSummary summary, IReadOnlyList<JobStepSummary>? steps = null)
    {
        var orderedSteps = steps?.OrderBy(step => step.Sequence).ToList() ?? [];
        var activeStep = orderedSteps.FirstOrDefault(step => step.Status == JobStepStatus.Running)
            ?? orderedSteps.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
        Id = summary.Id;
        Kind = summary.Kind;
        VideoTitle = string.IsNullOrWhiteSpace(summary.VideoTitle) ? "(未知标题)" : summary.VideoTitle;
        CreatedText = summary.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        StatusText = FormatStatus(summary, activeStep);
        ProgressValue = summary.ProgressPercent ?? 0;
        ShowProgress = summary.Status is DownloadJobStatus.Running or DownloadJobStatus.CancelRequested &&
                       summary.ProgressPercent.HasValue &&
                       (activeStep?.StepType is null or JobStepType.Download);
        EtaText = summary.EtaText is { Length: > 0 } eta ? $"ETA {eta}" : string.Empty;
        ErrorSummary = summary.ErrorSummary ?? string.Empty;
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
        Steps = orderedSteps.Select(step => new JobStepListItemViewModel(step, summary.AttemptNumber)).ToList();
        StepsSummary = Steps.Count == 0
            ? summary.Kind switch
            {
                JobKind.Transcription => "转录",
                JobKind.Workflow => "任务",
                _ => "下载"
            }
            : string.Join("、", Steps.Select(step => step.StepTitle).Distinct());
        MetadataText = $"{StepsSummary} · {CreatedText}";
        StepsHeader = $"步骤详情（{Steps.Count}）";
        StatusAutomationText = summary.ExitCode.HasValue
            ? $"状态：{StatusText}，退出码 {summary.ExitCode.Value}"
            : $"状态：{StatusText}";
    }

    public Guid Id { get; }
    public JobKind Kind { get; }
    public string VideoTitle { get; }
    public string CreatedText { get; }
    public string MetadataText { get; }
    public string StepsSummary { get; }
    public string StepsHeader { get; }
    public string StatusText { get; }
    public string StatusAutomationText { get; }
    public double ProgressValue { get; }
    public bool ShowProgress { get; }
    public string EtaText { get; }
    public string ErrorSummary { get; }
    public string? LogPath { get; }
    public bool CanCancel { get; }
    public bool CanRetry { get; }
    public bool CanDelete { get; }
    public bool IsCompleted { get; }
    public bool IsInProgress { get; }
    public bool IsFailure { get; }
    public bool HasLog { get; }
    public IReadOnlyList<JobStepListItemViewModel> Steps { get; }
    public bool HasSteps => Steps.Count > 0;

    public bool HasEta => !string.IsNullOrWhiteSpace(EtaText);
    public bool HasErrorSummary => !string.IsNullOrWhiteSpace(ErrorSummary);

    public override string ToString() => $"{VideoTitle}，{StatusText}";

    private static string FormatStatus(DownloadJobSummary summary, JobStepSummary? activeStep) => summary.Status switch
    {
        DownloadJobStatus.Pending or DownloadJobStatus.Queued => "排队中",
        DownloadJobStatus.Running when activeStep is { Status: JobStepStatus.Queued } =>
            $"等待{FormatStepTitle(activeStep.StepType)}",
        DownloadJobStatus.Running when activeStep?.StepType == JobStepType.Download ||
                                       (activeStep is null && summary.Kind != JobKind.Transcription) =>
            summary.ProgressPercent.HasValue
            ? $"下载中 ({summary.ProgressPercent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)"
            : "下载中",
        DownloadJobStatus.Running when activeStep?.StepType == JobStepType.Translate => "翻译中",
        DownloadJobStatus.Running => "转录中",
        DownloadJobStatus.CancelRequested => "正在取消…",
        DownloadJobStatus.Completed => "已完成",
        DownloadJobStatus.Failed => "失败",
        DownloadJobStatus.Cancelled => "已取消",
        DownloadJobStatus.Interrupted => "已中断",
        _ => summary.Status.ToString()
    };

    private static string FormatStepTitle(JobStepType stepType) => stepType switch
    {
        JobStepType.Download => "下载",
        JobStepType.Transcribe => "转录",
        JobStepType.Translate => "翻译",
        _ => stepType.ToString()
    };
}
