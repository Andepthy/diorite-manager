namespace DioriteManager.Core.Jobs;

/// <summary>
/// One user-requested task. Selected stages are fixed when the task is created;
/// the worker executes them in pipeline order (Download → Transcribe → Translate).
/// </summary>
public sealed record TaskWorkflowOptions(
    DownloadJobOptions Download,
    bool Transcribe,
    TranscriptionJobOptions Transcription,
    bool Translate = false)
{
    public bool HasDownloadStep =>
        Download.DownloadVideo || Download.DownloadThumbnail || Download.DownloadDescription;
}

public static class TaskWorkflowValidation
{
    public static string? ValidateForCreation(TaskWorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Download);

        if (options.Translate)
        {
            return "LLM 翻译步骤尚未实现，目前只能创建下载、转录或下载后自动转录的任务。";
        }

        if (!options.HasDownloadStep && !options.Transcribe)
        {
            return "至少选择一个任务步骤。";
        }

        if (options.HasDownloadStep &&
            DownloadJobValidation.ValidateForCreation(options.Download) is { } downloadError)
        {
            return downloadError;
        }

        return options.Transcribe
            ? TranscriptionJobValidation.Validate(options.Transcription)
            : null;
    }
}
