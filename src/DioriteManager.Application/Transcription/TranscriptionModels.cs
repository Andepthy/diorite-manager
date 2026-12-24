using DioriteManager.Application.Processes;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Transcription;

public sealed record FasterWhisperTranscriptionRequest(
    string VideoPath,
    string OutputDirectory,
    string? ConfiguredExecutablePath,
    bool VadFilter = true,
    bool UseBatched = true,
    string Model = TranscriptionJobOptions.DefaultModel,
    string Language = TranscriptionJobOptions.DefaultLanguage);

public sealed record FasterWhisperTranscriptionResult(
    bool IsSuccess,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    string? ErrorMessage,
    string? WarningMessage,
    string? OutputPath);

public interface IFasterWhisperTranscriber
{
    Task<FasterWhisperTranscriptionResult> TranscribeAsync(
        FasterWhisperTranscriptionRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}
