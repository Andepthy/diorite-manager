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
        IReadOnlyList<TextReplacementRule>? customRules = null)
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
            var line = sourceLine;
            if (options.ApplyCustomReplacements && customRules is { Count: > 0 })
            {
                foreach (var rule in customRules)
                {
                    if (!string.IsNullOrEmpty(rule.Source))
                    {
                        line = line.Replace(rule.Source, rule.Replacement ?? string.Empty, StringComparison.Ordinal);
                    }
                }
            }

            if (options.ApplySanitize)
            {
                line = Sanitize(line);
            }

            if (options.ConvertTraditionalToSimplified)
            {
                line = converter.Convert(line);
            }

            line = line.Trim();
            if (line.Length > 0)
            {
                resultingLines.Add(line);
            }
        }

        return resultingLines.Count == 0 ? text : string.Join("\n", resultingLines);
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
