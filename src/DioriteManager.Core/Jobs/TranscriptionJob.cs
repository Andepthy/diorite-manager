namespace DioriteManager.Core.Jobs;

public enum JobKind
{
    /// <summary>Legacy single-stage download attempt.</summary>
    Download = 0,

    /// <summary>Legacy standalone transcription attempt.</summary>
    Transcription = 1,

    /// <summary>Unified task whose selected stages are stored as ordered JobSteps.</summary>
    Workflow = 2
}

/// <summary>
/// Options captured by the legacy manual workflow for one faster-whisper run.
/// Model, device, language and decoding settings use that workflow's fixed defaults.
/// </summary>
public sealed record TranscriptionJobOptions(bool VadFilter = true, bool UseBatched = true)
{
    public static TranscriptionJobOptions Default { get; } = new();
}
