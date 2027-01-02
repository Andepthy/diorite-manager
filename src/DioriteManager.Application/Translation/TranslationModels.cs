using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Subtitles;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Translation;

public sealed record SubtitleTranslationRequest(
    Guid JobId,
    string SourceSrtPath,
    string StagingDirectory,
    string? ConfiguredExecutablePath,
    string ApiBase,
    string ApiKey,
    string Model,
    int BatchSize,
    int ThreadCount,
    string? Prompt,
    string TargetLanguage,
    TranslationPostProcessingOptions? PostProcessing = null,
    IReadOnlyList<TextReplacementRule>? CustomReplacements = null)
{
    public override string ToString() =>
        $"SubtitleTranslationRequest(JobId={JobId}, Model={Model}, BatchSize={BatchSize}, ThreadCount={ThreadCount})";
}

public sealed record SubtitleTranslationResult(
    bool IsSuccess,
    string? StagedOutputPath,
    string? ErrorMessage,
    string? WarningMessage,
    int RetriedBatchCount,
    int FallbackCueCount,
    int RepairedTimecodeCount,
    int? ExitCode,
    TimeSpan Duration,
    SubtitleProcessingDiagnostics? Diagnostics = null);

public interface ISubtitleTranslationService
{
    Task<SubtitleTranslationResult> TranslateAsync(
        SubtitleTranslationRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}

public sealed record SubtitleTranslationPipelineResult(
    bool IsSuccess,
    IReadOnlyList<SubtitleCue> Cues,
    string? ErrorMessage,
    string? WarningMessage,
    int RetriedBatchCount,
    int FallbackCueCount,
    int RepairedTimecodeCount,
    int? ExitCode,
    IReadOnlyList<SubtitleTimecodeMismatch>? TimecodeMismatches = null);

public sealed record VideoCaptionerExecutionRequest(
    string InputSrtPath,
    string OutputJsonPath,
    string StagingDirectory,
    string? ConfiguredExecutablePath,
    string ApiBase,
    string ApiKey,
    string Model,
    int BatchSize,
    int ThreadCount,
    string TargetLanguage,
    string? PromptFilePath)
{
    public override string ToString() =>
        $"VideoCaptionerExecutionRequest(Model={Model}, BatchSize={BatchSize}, ThreadCount={ThreadCount})";
}

public sealed record VideoCaptionerExecutionResult(
    bool IsSuccess,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    string? ErrorMessage);

public interface IVideoCaptionerExecutor
{
    Task<VideoCaptionerExecutionResult> ExecuteAsync(
        VideoCaptionerExecutionRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}
