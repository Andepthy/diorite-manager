using System.Globalization;
using System.Text.RegularExpressions;

namespace DioriteManager.Application.Playlists;

public sealed record VideoDescriptionRenderResult(
    bool IsSuccess,
    string Text,
    string? ErrorMessage)
{
    public static VideoDescriptionRenderResult Success(string text) => new(true, text, null);

    public static VideoDescriptionRenderResult Failure(string errorMessage) => new(false, string.Empty, errorMessage);
}

/// <summary>
/// Renders the saved description template for a single video. Only the documented
/// placeholders are recognized; other brace-delimited text is left untouched.
/// </summary>
public static partial class VideoDescriptionTemplateRenderer
{
    [GeneratedRegex(@"\{(title|url|date|custom)\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    public static VideoDescriptionRenderResult Render(
        string? template,
        string? title,
        string? url,
        DateOnly? publishedDate,
        string? customPlaceholder)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return VideoDescriptionRenderResult.Failure(
                "尚未配置视频简介模板。请先编辑播放列表，填写“视频简介模板”。");
        }

        var used = PlaceholderRegex().Matches(template)
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();
        if (used.Contains("title") &&
            (string.IsNullOrWhiteSpace(title) ||
             string.Equals(title, "(未知标题)", StringComparison.Ordinal)))
        {
            missing.Add("{title}（视频标题）");
        }

        if (used.Contains("url") && string.IsNullOrWhiteSpace(url))
        {
            missing.Add("{url}（视频 URL）");
        }

        if (used.Contains("date") && !publishedDate.HasValue)
        {
            missing.Add("{date}（发布日期）");
        }

        if (missing.Count > 0)
        {
            return VideoDescriptionRenderResult.Failure(
                $"无法生成简介：缺少{string.Join("、", missing)}。请先执行“重新获取数据”或补全视频元数据。");
        }

        var rendered = PlaceholderRegex().Replace(template, match => match.Groups[1].Value switch
        {
            "title" => title!,
            "url" => url!,
            "date" => publishedDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "custom" => customPlaceholder ?? string.Empty,
            _ => match.Value
        });
        if (string.IsNullOrWhiteSpace(rendered))
        {
            return VideoDescriptionRenderResult.Failure(
                "模板生成的简介为空，请填写 {custom} 或调整视频简介模板。");
        }

        return VideoDescriptionRenderResult.Success(rendered);
    }
}
