using System.Text.Json;
using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Translation;

/// <summary>Serializes the global custom replacement list into a task snapshot.</summary>
public static class TextReplacementSnapshot
{
    public static string? Serialize(IReadOnlyList<TextReplacementRule>? rules) =>
        rules is null || rules.Count == 0
            ? null
            : JsonSerializer.Serialize(
                rules.ToArray(),
                TextReplacementSnapshotJsonContext.Default.TextReplacementRuleArray);

    public static IReadOnlyList<TextReplacementRule> Deserialize(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot))
        {
            return [];
        }

        try
        {
            var rules = JsonSerializer.Deserialize(
                snapshot,
                TextReplacementSnapshotJsonContext.Default.TextReplacementRuleArray);
            return rules is null ? [] : TextReplacementRuleValidation.NormalizeAll(rules);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("自定义文本替换词表快照格式无效。", exception);
        }
    }
}
