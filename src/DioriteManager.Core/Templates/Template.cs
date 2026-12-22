using DioriteManager.Core.Playlists;

namespace DioriteManager.Core.Templates;

public enum TemplateKind
{
    Text = 0,
    Prompt = 1
}

/// <summary>
/// A reusable, user-managed text or prompt body. Playlist templates remain independent
/// snapshots after a library template is applied.
/// </summary>
public sealed class Template
{
    public Guid Id { get; set; }

    public TemplateKind Kind { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public static class TemplateValidation
{
    public const int MaxNameLength = 160;

    public const int MaxContentLength = PlaylistValidation.MaxTemplateLength;

    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "模板名称不能为空。";
        }

        return name.Trim().Length > MaxNameLength
            ? $"模板名称不能超过 {MaxNameLength} 个字符。"
            : null;
    }

    public static string? ValidateContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return "模板正文不能为空。";
        }

        return content.Length > MaxContentLength
            ? $"模板正文不能超过 {MaxContentLength} 个字符。"
            : null;
    }
}
