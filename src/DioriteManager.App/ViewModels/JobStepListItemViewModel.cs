using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

public sealed record JobStepListItemViewModel
{
    public JobStepListItemViewModel(JobStepSummary step, int attemptNumber)
    {
        Id = step.Id;
        JobId = step.JobId;
        StepTitle = step.StepType switch
        {
            JobStepType.Download => "下载",
            JobStepType.Transcribe => "转录",
            JobStepType.Translate => "翻译",
            _ => step.StepType.ToString()
        };
        StatusText = step.Status switch
        {
            JobStepStatus.Queued => "排队中",
            JobStepStatus.Running => "进行中",
            JobStepStatus.Succeeded => "已完成",
            JobStepStatus.SucceededWithWarning => "已完成（有警告）",
            JobStepStatus.Failed => "失败",
            JobStepStatus.Cancelled => "已取消",
            JobStepStatus.Interrupted => "已中断",
            JobStepStatus.Skipped => "未执行",
            _ => step.Status.ToString()
        };
        AttemptNumber = attemptNumber;
        DisplayText = $"{StepTitle} · {StatusText} · {step.ToolName}";
        ExitCodeText = step.ExitCode.HasValue ? $"退出码 {step.ExitCode.Value}" : string.Empty;
        ErrorSummary = step.ErrorSummary ?? string.Empty;
        LogPath = step.LogPath;
    }

    public Guid Id { get; }
    public Guid JobId { get; }
    public string StepTitle { get; }
    public string StatusText { get; }
    public int AttemptNumber { get; }
    public string DisplayText { get; }
    public string ExitCodeText { get; }
    public string ErrorSummary { get; }
    public string? LogPath { get; }
    public bool HasExitCode => !string.IsNullOrWhiteSpace(ExitCodeText);
    public bool HasErrorSummary => !string.IsNullOrWhiteSpace(ErrorSummary);
    public bool HasLog => !string.IsNullOrWhiteSpace(LogPath);
}
