using System.Globalization;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed class JobListItemViewModel
{
    public JobListItemViewModel(DownloadJobSummary summary, IReadOnlyList<JobStepSummary>? steps = null)
    {
        Id = summary.Id;
        VideoTitle = string.IsNullOrWhiteSpace(summary.VideoTitle) ? "(未知标题)" : summary.VideoTitle;
        PlaylistName = summary.PlaylistName;
        AttemptNumber = summary.AttemptNumber;
        CreatedText = summary.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        Subtitle = $"{summary.PlaylistName} · 第 {summary.AttemptNumber} 次尝试 · {CreatedText}";
        StatusText = FormatStatus(summary.Status, summary.ProgressPercent);
        ProgressValue = summary.ProgressPercent ?? 0;
        ShowProgress = summary.Status is DownloadJobStatus.Running or DownloadJobStatus.CancelRequested &&
                       summary.ProgressPercent.HasValue;
        EtaText = summary.EtaText is { Length: > 0 } eta ? $"ETA {eta}" : string.Empty;
        ExitCodeText = summary.ExitCode.HasValue ? $"退出码 {summary.ExitCode.Value}" : string.Empty;
        ErrorSummary = summary.ErrorSummary ?? string.Empty;
        LogPath = summary.LogPath;
        CanCancel = summary.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or DownloadJobStatus.Running;
        CanRetry = summary.Status is DownloadJobStatus.Failed or DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted;
        CanRemove = summary.Status is DownloadJobStatus.Completed or DownloadJobStatus.Failed or
            DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted;
        IsCompleted = summary.Status == DownloadJobStatus.Completed;
        IsInProgress = summary.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
            DownloadJobStatus.Running or DownloadJobStatus.CancelRequested;
        IsFailure = !IsCompleted && !IsInProgress;
        HasLog = !string.IsNullOrWhiteSpace(summary.LogPath);
        Steps = steps?.Select(step => new JobStepListItemViewModel(step, summary.AttemptNumber)).ToList() ?? [];
        StepsSummary = Steps.Count == 0
            ? "下载"
            : string.Join("、", Steps.Select(step => step.StepTitle).Distinct());
        MetadataText = $"{StepsSummary} · {CreatedText}";
        DetailsText = $"{summary.PlaylistName} · 第 {summary.AttemptNumber} 次尝试" +
            (string.IsNullOrWhiteSpace(ExitCodeText) ? string.Empty : $" · {ExitCodeText}");
        StepsHeader = $"步骤详情（{Steps.Count}）";
        StatusAutomationText = $"状态：{StatusText}";
    }

    public Guid Id { get; }
    public string VideoTitle { get; }
    public string PlaylistName { get; }
    public int AttemptNumber { get; }
    public string CreatedText { get; }
    public string Subtitle { get; }
    public string MetadataText { get; }
    public string DetailsText { get; }
    public string StepsSummary { get; }
    public string StepsHeader { get; }
    public string StatusText { get; }
    public string StatusAutomationText { get; }
    public double ProgressValue { get; }
    public bool ShowProgress { get; }
    public string EtaText { get; }
    public string ExitCodeText { get; }
    public string ErrorSummary { get; }
    public string? LogPath { get; }
    public bool CanCancel { get; }
    public bool CanRetry { get; }
    public bool CanRemove { get; }
    public bool IsCompleted { get; }
    public bool IsInProgress { get; }
    public bool IsFailure { get; }
    public bool HasLog { get; }
    public IReadOnlyList<JobStepListItemViewModel> Steps { get; }
    public bool HasSteps => Steps.Count > 0;

    public bool HasEta => !string.IsNullOrWhiteSpace(EtaText);
    public bool HasExitCode => !string.IsNullOrWhiteSpace(ExitCodeText);
    public bool HasErrorSummary => !string.IsNullOrWhiteSpace(ErrorSummary);

    public override string ToString() => $"{VideoTitle}，{StatusText}";

    private static string FormatStatus(DownloadJobStatus status, double? progress) => status switch
    {
        DownloadJobStatus.Pending or DownloadJobStatus.Queued => "排队中",
        DownloadJobStatus.Running => progress.HasValue
            ? $"下载中 ({progress.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)"
            : "下载中",
        DownloadJobStatus.CancelRequested => "正在取消…",
        DownloadJobStatus.Completed => "已完成",
        DownloadJobStatus.Failed => "失败",
        DownloadJobStatus.Cancelled => "已取消",
        DownloadJobStatus.Interrupted => "已中断",
        _ => status.ToString()
    };
}
