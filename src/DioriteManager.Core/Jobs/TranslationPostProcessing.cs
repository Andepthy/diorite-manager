namespace DioriteManager.Core.Jobs;

/// <summary>
/// Per-task switches for the application-side Chinese subtitle post-processing step.
/// The switches are snapshotted when the task is created; older tasks default to all off.
/// </summary>
public sealed record TranslationPostProcessingOptions(
    bool ApplyCustomReplacements = true,
    bool ApplySanitize = true,
    bool ConvertTraditionalToSimplified = true)
{
    public static TranslationPostProcessingOptions Default { get; } = new();

    public static TranslationPostProcessingOptions None { get; } = new(false, false, false);

    public bool IsEnabled => ApplyCustomReplacements || ApplySanitize || ConvertTraditionalToSimplified;
}
