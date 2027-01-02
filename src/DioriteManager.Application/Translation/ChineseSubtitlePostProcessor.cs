using DioriteManager.Application.Settings;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Translation;

/// <summary>
/// Application-side post-processing for translated Chinese subtitles:
/// custom text replacements, built-in punctuation sanitizing, then Traditional to
/// Simplified character conversion. Rules are applied to each subtitle line; lines
/// emptied by post-processing are dropped, and a cue whose text becomes completely
/// empty keeps its pre-processing translation.
/// </summary>
public sealed class ChineseSubtitlePostProcessor(ITraditionalToSimplifiedConverter converter)
{
    private static readonly (string From, string To)[] SanitizeRules =
    [
        ("。 ", "。"),
        ("？ ", "？"),
        ("！ ", "！"),
        ("。", " "),
        ("，", " "),
        ("、", " "),
        ("...", "…"),
        ("……", "…"),
        ("  ", " ")
    ];

    public string Process(
        string text,
        TranslationPostProcessingOptions options,
        IReadOnlyList<TextReplacementRule>? customRules = null,
        SubtitleProcessingDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(text) || !options.IsEnabled)
        {
            return text;
        }

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var resultingLines = new List<string>();
        foreach (var sourceLine in normalized.Split('\n'))
        {
            var line = TransformLine(sourceLine, options, customRules, diagnostics: diagnostics);
            if (line.Length > 0)
            {
                resultingLines.Add(line);
            }
        }

        return resultingLines.Count == 0 ? text : string.Join("\n", resultingLines);
    }

    /// <summary>
    /// Applies the enabled post-processing steps to a single line in order:
    /// custom replacements, built-in punctuation sanitizing, then Traditional to
    /// Simplified conversion. Empty and whitespace-only lines stay empty instead of
    /// being removed. Subtitle processing trims the result; callers that preserve a
    /// whole file's whitespace can pass <paramref name="trimResult"/> as false.
    /// </summary>
    public string TransformLine(
        string line,
        TranslationPostProcessingOptions options,
        IReadOnlyList<TextReplacementRule>? customRules = null,
        bool trimResult = true,
        SubtitleProcessingDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(line) || !options.IsEnabled)
        {
            return line;
        }

        var result = line;
        if (options.ApplyCustomReplacements && customRules is { Count: > 0 })
        {
            foreach (var rule in customRules)
            {
                if (!string.IsNullOrEmpty(rule.Source))
                {
                    result = result.Replace(rule.Source, rule.Replacement ?? string.Empty, StringComparison.Ordinal);
                }
            }
        }

        if (options.ApplySanitize)
        {
            result = Sanitize(result);
        }

        if (options.ConvertTraditionalToSimplified)
        {
            var beforeConversion = result;
            result = converter.Convert(result);
            diagnostics?.RecordTraditionalConversion(beforeConversion, result);
        }

        return trimResult ? result.Trim() : result;
    }

    private static string Sanitize(string line)
    {
        foreach (var (from, to) in SanitizeRules)
        {
            line = line.Replace(from, to, StringComparison.Ordinal);
        }

        while (line.Contains("  ", StringComparison.Ordinal))
        {
            line = line.Replace("  ", " ", StringComparison.Ordinal);
        }

        return line.Trim();
    }
}
