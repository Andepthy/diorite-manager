using DioriteManager.Core.Playlists;

namespace DioriteManager.Core.Tests;

public class PlaylistValidationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateName_RejectsEmptyOrWhitespace(string? name)
    {
        Assert.NotNull(PlaylistValidation.ValidateName(name));
    }

    [Fact]
    public void ValidateName_RejectsTooLongName()
    {
        var tooLong = new string('a', PlaylistValidation.MaxNameLength + 1);
        Assert.NotNull(PlaylistValidation.ValidateName(tooLong));
    }

    [Fact]
    public void ValidateName_AcceptsValidNameAtBoundary()
    {
        var exact = new string('a', PlaylistValidation.MaxNameLength);
        Assert.Null(PlaylistValidation.ValidateName(exact));
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PL123")]
    [InlineData("http://example.com/list")]
    public void ValidateUrl_AcceptsHttpUrls(string? url)
    {
        Assert.Null(PlaylistValidation.ValidateUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateUrl_RejectsEmpty(string? url)
    {
        Assert.NotNull(PlaylistValidation.ValidateUrl(url));
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://example.com/file")]
    [InlineData("file:///C:/Videos")]
    public void ValidateUrl_RejectsInvalidUrls(string url)
    {
        Assert.NotNull(PlaylistValidation.ValidateUrl(url));
    }

    [Fact]
    public void ValidateOptionalDirectoryPath_AcceptsEmptyAndAbsolutePath()
    {
        Assert.Null(PlaylistValidation.ValidateOptionalDirectoryPath(null, "工作文件夹"));
        Assert.Null(PlaylistValidation.ValidateOptionalDirectoryPath("   ", "工作文件夹"));

        var rooted = Path.GetTempPath();
        Assert.Null(PlaylistValidation.ValidateOptionalDirectoryPath(rooted, "工作文件夹"));
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("videos")]
    public void ValidateOptionalDirectoryPath_RejectsRelativePath(string path)
    {
        Assert.NotNull(PlaylistValidation.ValidateOptionalDirectoryPath(path, "工作文件夹"));
    }

    [Fact]
    public void ValidateOptionalTemplate_EnforcesMaxLength()
    {
        Assert.Null(PlaylistValidation.ValidateOptionalTemplate(null, "视频简介模板"));
        Assert.Null(PlaylistValidation.ValidateOptionalTemplate(new string('x', PlaylistValidation.MaxTemplateLength), "视频简介模板"));
        Assert.NotNull(PlaylistValidation.ValidateOptionalTemplate(new string('x', PlaylistValidation.MaxTemplateLength + 1), "视频简介模板"));
    }
}
