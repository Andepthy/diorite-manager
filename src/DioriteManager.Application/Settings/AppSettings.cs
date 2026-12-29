using System.Text.Json.Serialization;

namespace DioriteManager.Application.Settings;

[JsonConverter(typeof(CamelCaseEnumConverter<AppThemePreference>))]
public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

/// <summary>
/// Locally stored application preferences, including the plain-text LLM API keys
/// the user explicitly requested to keep in the local settings file.
/// </summary>
public sealed record AppSettings
{
    public string? YtDlpPath { get; set; }

    public string? FasterWhisperPath { get; set; }

    public string? VideoCaptionerPath { get; set; }

    public LlmTranslationProfile[] LlmProfiles { get; set; } = [];

    public int LlmBatchSize { get; set; } = LlmTranslationSettingsValidation.DefaultBatchSize;

    public int LlmThreadCount { get; set; } = LlmTranslationSettingsValidation.DefaultThreadCount;

    public AppThemePreference Theme { get; set; } = AppThemePreference.System;

    /// <summary>
    /// Shows a Windows system notification when a task finishes (completed or failed).
    /// Defaults to on so users notice completion while working in other applications.
    /// </summary>
    public bool TaskCompletionNotificationEnabled { get; set; } = true;

    /// <summary>Global custom replacement list applied to translated subtitle lines in order.</summary>
    public TextReplacementRule[] TextReplacementRules { get; set; } = [];

    public static AppSettings Default { get; } = new();
}

public interface IAppSettingsService
{
    string SettingsFilePath { get; }

    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

public interface IThemeApplier
{
    void Apply(AppThemePreference preference);
}

public static class SettingsValidation
{
    public const string YtDlpPathField = "YtDlpPath";
    public const string FasterWhisperPathField = "FasterWhisperPath";
    public const string VideoCaptionerPathField = "VideoCaptionerPath";
    public const string TextReplacementRulesField = "TextReplacementRules";
    public const int MaxPathLength = 1024;

    public static AppSettings Normalize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            YtDlpPath = NormalizeOptionalPath(settings.YtDlpPath),
            FasterWhisperPath = NormalizeOptionalPath(settings.FasterWhisperPath),
            VideoCaptionerPath = NormalizeOptionalPath(settings.VideoCaptionerPath),
            LlmProfiles = settings.LlmProfiles is null
                ? []
                : settings.LlmProfiles
                    .Select(LlmProfileValidation.Normalize)
                    .ToArray(),
            TextReplacementRules = TextReplacementRuleValidation.NormalizeAll(settings.TextReplacementRules)
        };
    }

    public static IReadOnlyDictionary<string, string> Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new Dictionary<string, string>();

        if (ValidateToolPath(settings.YtDlpPath, "yt-dlp") is { } ytDlpError)
        {
            errors[YtDlpPathField] = ytDlpError;
        }

        if (ValidateToolPath(settings.FasterWhisperPath, "faster-whisper-xxl") is { } whisperError)
        {
            errors[FasterWhisperPathField] = whisperError;
        }

        if (ValidateToolPath(settings.VideoCaptionerPath, "VideoCaptioner") is { } captionerError)
        {
            errors[VideoCaptionerPathField] = captionerError;
        }

        if (LlmTranslationSettingsValidation.ValidateBatchSize(settings.LlmBatchSize) is { } batchSizeError)
        {
            errors[LlmTranslationSettingsValidation.BatchSizeField] = batchSizeError;
        }

        if (LlmTranslationSettingsValidation.ValidateThreadCount(settings.LlmThreadCount) is { } threadCountError)
        {
            errors[LlmTranslationSettingsValidation.ThreadCountField] = threadCountError;
        }

        if (TextReplacementRuleValidation.ValidateRuleSet(settings.TextReplacementRules) is { } rulesError)
        {
            errors[TextReplacementRulesField] = rulesError;
        }

        return errors;
    }

    private static string? ValidateToolPath(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (trimmed.Length > MaxPathLength)
        {
            return $"{label} 路径不能超过 {MaxPathLength} 个字符。";
        }

        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(trimmed))
        {
            return $"{label} 必须填写绝对路径，或留空以从 PATH 调用。";
        }

        if (!File.Exists(trimmed))
        {
            return $"找不到 {label}：{trimmed}";
        }

        return null;
    }

    private static string? NormalizeOptionalPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}
