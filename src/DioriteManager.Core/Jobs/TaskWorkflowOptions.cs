namespace DioriteManager.Core.Jobs;

/// <summary>
/// One user-requested task. Selected stages are fixed when the task is created;
/// the worker executes them in pipeline order (Download → Transcribe → Translate).
/// </summary>
public sealed record TaskWorkflowOptions(
    DownloadJobOptions Download,
    bool Transcribe,
    TranscriptionJobOptions Transcription,
    TranslationJobOptions? Translation = null)
{
    public bool HasDownloadStep =>
        Download.DownloadVideo || Download.DownloadThumbnail || Download.DownloadDescription;

    public bool Translate => Translation is not null;
}

/// <summary>
/// User-selected LLM profile for the translation stage. Its non-secret settings,
/// post-processing switches and the playlist prompt are snapshotted into the task when
/// the task is created.
/// </summary>
public sealed record TranslationJobOptions(
    Guid ProfileId,
    TranslationPostProcessingOptions? PostProcessing = null)
{
    public TranslationPostProcessingOptions EffectivePostProcessing =>
        PostProcessing ?? TranslationPostProcessingOptions.None;
}

public static class TranslationJobValidation
{
    public const string DefaultTargetLanguage = "zh-Hans";

    public static string? Validate(TranslationJobOptions? options) =>
        options is null
            ? null
            : options.ProfileId == Guid.Empty
                ? "请选择用于字幕翻译的 LLM 配置。"
                : null;
}

public static class TaskWorkflowValidation
{
    public static string? ValidateForCreation(TaskWorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Download);

        if (!options.HasDownloadStep && !options.Transcribe && !options.Translate)
        {
            return "至少选择一个任务步骤。";
        }

        if (options.HasDownloadStep &&
            DownloadJobValidation.ValidateForCreation(options.Download) is { } downloadError)
        {
            return downloadError;
        }

        if (options.Transcribe &&
            TranscriptionJobValidation.Validate(options.Transcription) is { } transcriptionError)
        {
            return transcriptionError;
        }

        return TranslationJobValidation.Validate(options.Translation);
    }
}
