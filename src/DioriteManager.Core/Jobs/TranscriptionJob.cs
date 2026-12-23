namespace DioriteManager.Core.Jobs;

public enum JobKind
{
    Download = 0,
    Transcription = 1
}

/// <summary>
/// Options captured by the legacy manual workflow for one faster-whisper run.
/// Model, device, language and decoding settings use that workflow's fixed defaults.
/// </summary>
public sealed record TranscriptionJobOptions(bool VadFilter = true, bool UseBatched = true)
{
    public static TranscriptionJobOptions Default { get; } = new();
}
