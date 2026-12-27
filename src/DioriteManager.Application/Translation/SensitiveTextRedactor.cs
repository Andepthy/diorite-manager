using System.Text.RegularExpressions;

namespace DioriteManager.Application.Translation;

public static partial class SensitiveTextRedactor
{
    public static string Redact(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var redacted = text;
        if (!string.IsNullOrWhiteSpace(secret))
        {
            redacted = redacted.Replace(secret, "***", StringComparison.Ordinal);
        }

        redacted = AuthorizationRegex().Replace(redacted, "$1***");
        redacted = ApiKeyRegex().Replace(redacted, "$1***");
        return redacted;
    }

    [GeneratedRegex(@"(?i)(Authorization\s*[:=]\s*Bearer\s+)\S+")]
    private static partial Regex AuthorizationRegex();

    [GeneratedRegex(@"(?i)((?:api[_-]?key|access[_-]?token)\s*[:=]\s*)[^\s,;]+")]
    private static partial Regex ApiKeyRegex();
}
