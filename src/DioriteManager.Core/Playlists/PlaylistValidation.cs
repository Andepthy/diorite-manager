namespace DioriteManager.Core.Playlists;

/// <summary>
/// Pure validation rules for creating and editing playlists.
/// </summary>
public static class PlaylistValidation
{
    public const int MaxNameLength = 120;
    public const int MaxUrlLength = 2048;
    public const int MaxPathLength = 1024;
    public const int MaxTemplateLength = 16000;

    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "请输入播放列表名称。";
        }

        if (name.Trim().Length > MaxNameLength)
        {
            return $"播放列表名称不能超过 {MaxNameLength} 个字符。";
        }

        return null;
    }

    public static string? ValidateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "请填写 YouTube URL。";
        }

        var trimmed = url.Trim();
        if (trimmed.Length > MaxUrlLength)
        {
            return $"YouTube URL 不能超过 {MaxUrlLength} 个字符。";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "请输入有效的 http 或 https URL。";
        }

        return null;
    }

    public static string? ValidateOptionalDirectoryPath(string? path, string fieldLabel)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (trimmed.Length > MaxPathLength)
        {
            return $"{fieldLabel}路径不能超过 {MaxPathLength} 个字符。";
        }

        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(trimmed))
        {
            return $"{fieldLabel}必须是有效的绝对路径。";
        }

        return null;
    }

    public static string? ValidateOptionalTemplate(string? template, string fieldLabel)
    {
        if (string.IsNullOrEmpty(template))
        {
            return null;
        }

        if (template.Length > MaxTemplateLength)
        {
            return $"{fieldLabel}不能超过 {MaxTemplateLength} 个字符。";
        }

        return null;
    }

    public static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
