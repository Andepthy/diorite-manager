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
/// Options captured for one faster-whisper transcription step. Model and language are
/// user-selectable; device, compute type and decoding settings use the verified defaults.
/// </summary>
public sealed record TranscriptionJobOptions(
    bool VadFilter = true,
    bool UseBatched = true,
    string Model = TranscriptionJobOptions.DefaultModel,
    string Language = TranscriptionJobOptions.DefaultLanguage)
{
    public const string DefaultModel = "large-v3-turbo";
    public const string DefaultLanguage = "en";
    public const int MaxModelLength = 64;
    public const int MaxLanguageLength = 64;

    public static IReadOnlyList<string> SupportedModels { get; } =
    [
        "large-v3-turbo",
        "large-v3",
        "large-v2",
        "large-v1",
        "distil-large-v3",
        "distil-large-v2",
        "distil-medium.en",
        "distil-small.en",
        "medium",
        "medium.en",
        "small",
        "small.en",
        "base",
        "base.en",
        "tiny",
        "tiny.en"
    ];

    public static TranscriptionJobOptions Default { get; } = new();
}

public static class TranscriptionJobValidation
{
    public static string? Validate(TranscriptionJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var model = options.Model?.Trim();
        if (string.IsNullOrWhiteSpace(model) || !TranscriptionJobOptions.SupportedModels.Contains(model, StringComparer.Ordinal))
        {
            return "请选择受支持的转录模型。";
        }

        var language = options.Language?.Trim() ?? string.Empty;
        if (language.Length > TranscriptionJobOptions.MaxLanguageLength ||
            language.Any(char.IsControl))
        {
            return "转录语言无效；请填写语言代码或英文语言名称，留空自动检测。";
        }

        return null;
    }
}
