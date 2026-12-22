using DioriteManager.Application.Playlists;

namespace DioriteManager.Application.Tests;

public sealed class VideoDescriptionTemplateRendererTests
{
    [Fact]
    public void Render_ReplacesAllSupportedPlaceholdersInOnePass()
    {
        var result = VideoDescriptionTemplateRenderer.Render(
            "标题：{title}\n链接：{url}\n日期：{date}\n自定义：{custom}\n重复：{title}",
            "示例视频",
            "https://www.youtube.com/watch?v=abc",
            new DateOnly(2026, 2, 3),
            "2026-12-07");

        Assert.True(result.IsSuccess);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(
            "标题：示例视频\n链接：https://www.youtube.com/watch?v=abc\n日期：2026-02-03\n自定义：2026-12-07\n重复：示例视频",
            result.Text);
    }

    [Fact]
    public void Render_DoesNotReinterpretPlaceholderTokensInsideSubstitutedValuesOrUnknownBraces()
    {
        var result = VideoDescriptionTemplateRenderer.Render(
            "{title} | {custom} | {unknown} | {Title}",
            "标题里有 {url}",
            "https://example.test/watch",
            new DateOnly(2026, 2, 3),
            "{date}");

        Assert.True(result.IsSuccess);
        Assert.Equal("标题里有 {url} | {date} | {unknown} | {Title}", result.Text);
    }

    [Fact]
    public void Render_AllowsEmptyOptionalCustomValueAndPreservesSurroundingText()
    {
        var result = VideoDescriptionTemplateRenderer.Render(
            "前缀 {custom} 后缀",
            "标题",
            null,
            null,
            null);

        Assert.True(result.IsSuccess);
        Assert.Equal("前缀  后缀", result.Text);
    }

    [Fact]
    public void Render_ReportsMissingTemplateDataWithoutReturningPartialText()
    {
        var result = VideoDescriptionTemplateRenderer.Render(
            "{title} / {url} / {date} / {custom}",
            "(未知标题)",
            " ",
            null,
            "自定义");

        Assert.False(result.IsSuccess);
        Assert.Equal(string.Empty, result.Text);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("{title}（视频标题）", result.ErrorMessage);
        Assert.Contains("{url}（视频 URL）", result.ErrorMessage);
        Assert.Contains("{date}（发布日期）", result.ErrorMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n ")]
    public void Render_RejectsMissingTemplate(string? template)
    {
        var result = VideoDescriptionTemplateRenderer.Render(template, "标题", "https://example.test", null, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("尚未配置视频简介模板", result.ErrorMessage);
    }

    [Fact]
    public void Render_RejectsTemplateThatOnlyProducesWhitespace()
    {
        var result = VideoDescriptionTemplateRenderer.Render(
            "  {custom}  ",
            "标题",
            "https://example.test",
            null,
            "   ");

        Assert.False(result.IsSuccess);
        Assert.Contains("生成的简介为空", result.ErrorMessage);
    }

    [Fact]
    public void ChapterFormatter_UsesMinuteOrHourTimestampsAndOneLinePerChapter()
    {
        var text = VideoChapterTextFormatter.Format(
        [
            new PlaylistVideoChapterDto("开场", TimeSpan.FromSeconds(5), null),
            new PlaylistVideoChapterDto("正文", new TimeSpan(1, 2, 3), null),
            new PlaylistVideoChapterDto("   ", TimeSpan.FromMinutes(-1), null)
        ]);

        var expected = string.Join(
            Environment.NewLine,
            "00:05 开场",
            "1:02:03 正文",
            "00:00 未命名章节");
        Assert.Equal(expected, text);
    }

    [Fact]
    public void ChapterFormatter_ReturnsEmptyTextForNoChapters()
    {
        Assert.Equal(string.Empty, VideoChapterTextFormatter.Format([]));
    }
}
