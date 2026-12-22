namespace DioriteManager.Core.Playlists;

/// <summary>
/// Two-character codes shown in the first table column. Auto codes increase from 01;
/// when a custom code such as "02" appears in the middle, later auto codes skip it.
/// </summary>
public static class PlaylistCodePolicy
{
    public const int MaxCustomCodeLength = 2;

    public static string? ValidateCustomCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var trimmed = code.Trim();
        if (trimmed.Length > MaxCustomCodeLength)
        {
            return $"自定义代码不能超过 {MaxCustomCodeLength} 个字符。";
        }

        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Any(char.IsControl))
        {
            return "自定义代码不能包含空白或控制字符。";
        }

        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "自定义代码不能包含文件名不允许的字符。";
        }

        return null;
    }

    public static string? NormalizeCustomCode(string? code)
    {
        return string.IsNullOrWhiteSpace(code) ? null : code.Trim();
    }

    /// <summary>
    /// Reassigns codes of non-custom items in display order. Custom codes are kept.
    /// </summary>
    public static void ReassignAutoCodes(IReadOnlyList<PlaylistItem> orderedItems)
    {
        ArgumentNullException.ThrowIfNull(orderedItems);

        var reserved = orderedItems
            .Where(item => item.IsCodeCustom && !string.IsNullOrWhiteSpace(item.Code))
            .Select(item => item.Code.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nextAuto = 1;
        foreach (var item in orderedItems)
        {
            if (item.IsCodeCustom)
            {
                var code = item.Code.Trim();
                item.Code = code;

                // A numeric custom code advances the sequence. Auto codes following it
                // continue after the custom number instead of colliding with it.
                if (code.Length == MaxCustomCodeLength &&
                    int.TryParse(code, out var number) &&
                    number >= nextAuto)
                {
                    nextAuto = number + 1;
                }

                continue;
            }

            while (true)
            {
                var candidate = FormatAutoCode(nextAuto);
                if (!reserved.Contains(candidate))
                {
                    item.Code = candidate;
                    nextAuto++;
                    break;
                }

                nextAuto++;
            }
        }
    }

    public static string FormatAutoCode(int number)
    {
        return number.ToString("D2");
    }
}
