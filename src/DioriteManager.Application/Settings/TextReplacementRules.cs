namespace DioriteManager.Application.Settings;

/// <summary>One user-defined text replacement applied to translated subtitle lines.</summary>
public sealed record TextReplacementRule(string Source, string Replacement);

public static class TextReplacementRuleValidation
{
    public const string SourceField = "Source";
    public const string ReplacementField = "Replacement";
    public const int MaxSourceLength = 200;
    public const int MaxReplacementLength = 200;
    public const int MaxRuleCount = 500;

    public static TextReplacementRule Normalize(TextReplacementRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new TextReplacementRule(
            rule.Source?.Trim() ?? string.Empty,
            rule.Replacement?.Trim() ?? string.Empty);
    }

    public static TextReplacementRule[] NormalizeAll(IEnumerable<TextReplacementRule>? rules) =>
        rules is null
            ? []
            : rules.Select(Normalize).ToArray();

    public static IReadOnlyDictionary<string, string> Validate(TextReplacementRule rule)
    {
        var normalized = Normalize(rule);
        var errors = new Dictionary<string, string>();
        if (normalized.Source.Length == 0)
        {
            errors[SourceField] = "请填写要替换的原文。";
        }
        else if (normalized.Source.Length > MaxSourceLength)
        {
            errors[SourceField] = $"原文不能超过 {MaxSourceLength} 个字符。";
        }
        else if (normalized.Source.Contains('\n') || normalized.Source.Contains('\r'))
        {
            errors[SourceField] = "原文不能包含换行。";
        }

        if (normalized.Replacement.Length > MaxReplacementLength)
        {
            errors[ReplacementField] = $"替换内容不能超过 {MaxReplacementLength} 个字符。";
        }
        else if (normalized.Replacement.Contains('\n') || normalized.Replacement.Contains('\r'))
        {
            errors[ReplacementField] = "替换内容不能包含换行。";
        }

        return errors;
    }

    public static string? ValidateRuleSet(IReadOnlyList<TextReplacementRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count > MaxRuleCount)
        {
            return $"替换词条不能超过 {MaxRuleCount} 条。";
        }

        var seenSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawRule in rules)
        {
            var rule = Normalize(rawRule);
            var errors = Validate(rule);
            if (errors.Count > 0)
            {
                var label = rule.Source.Length == 0 ? "未填写原文的词条" : $"替换词条“{rule.Source}”";
                return $"{label}无效：{errors.Values.First()}";
            }

            if (!seenSources.Add(rule.Source))
            {
                return $"存在重复的替换原文：“{rule.Source}”。";
            }
        }

        return null;
    }
}
