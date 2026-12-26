using DioriteManager.Application.Downloads;

namespace DioriteManager.Application.Tests;

public sealed class DownloadOutputInspectorTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-output-inspector-{Guid.NewGuid():N}");

    [Fact]
    public void SanitizeYtDlpTitle_MatchesWindowsFilenameReplacements()
    {
        var sanitized = DownloadFileNaming.SanitizeYtDlpTitle("A/B\\C:D*E?F\"G<H>I|J\nK\tL\u0001M... ");

        Assert.Equal("A⧸B⧹C：D＊E？F＂G＜H＞I｜J KLM", sanitized);
    }

    [Fact]
    public void Inspect_MatchesTitleOnlyFilesAndIgnoresIntermediates()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "My Video.mp4"), "media");
        File.WriteAllText(Path.Combine(_directory, "My Video.f137.mp4"), "intermediate video");
        File.WriteAllText(Path.Combine(_directory, "My Video.f140.m4a"), "intermediate audio");
        File.WriteAllText(Path.Combine(_directory, "My Video.png"), "thumb");
        File.WriteAllText(Path.Combine(_directory, "My Video.description"), "desc");
        File.WriteAllText(Path.Combine(_directory, "My Video.mp4.part"), "partial");
        File.WriteAllText(Path.Combine(_directory, "My Video.f137.mp4.part"), "intermediate partial");
        File.WriteAllText(Path.Combine(_directory, "My Video [abc].mp4"), "legacy");
        File.WriteAllText(Path.Combine(_directory, "Other.mp4"), "other");

        var inspection = DownloadOutputInspector.Inspect(_directory, "My Video", "abc");

        Assert.Equal(3, inspection.CompletedFiles.Count);
        Assert.Equal(2, inspection.PartialFiles.Count);
        Assert.Equal(1, inspection.MediaFileCount);
        Assert.Equal(1, inspection.ThumbnailFileCount);
        Assert.Equal(1, inspection.DescriptionFileCount);
        Assert.DoesNotContain(inspection.CompletedFiles, path => path.EndsWith("f137.mp4", StringComparison.Ordinal));
        Assert.DoesNotContain(inspection.CompletedFiles, path => path.EndsWith("f140.m4a", StringComparison.Ordinal));
        Assert.DoesNotContain(inspection.CompletedFiles, path => path.Contains("[abc]", StringComparison.Ordinal));
    }

    [Fact]
    public void Inspect_FallsBackToLegacyIdTaggedFilesWhenNoTitleOnlyFilesExist()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "旧视频 [abc].mp4"), "media");
        File.WriteAllText(Path.Combine(_directory, "旧视频 [abc].png"), "thumb");
        File.WriteAllText(Path.Combine(_directory, "旧视频 [abc].mp4.part"), "partial");
        File.WriteAllText(Path.Combine(_directory, "Other [zzz].mp4"), "other");

        var inspection = DownloadOutputInspector.Inspect(_directory, "旧视频", "abc");

        Assert.Equal(2, inspection.CompletedFiles.Count);
        Assert.Single(inspection.PartialFiles);
        Assert.Equal(1, inspection.MediaFileCount);
        Assert.Equal(1, inspection.ThumbnailFileCount);
    }

    [Fact]
    public void Inspect_UsesSanitizedTitleForSpecialCharacters()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "Test：A ⧸ B？ ＂C＂.mp4"), "media");

        var inspection = DownloadOutputInspector.Inspect(_directory, "Test：A / B? \"C\"");

        Assert.Single(inspection.CompletedFiles);
        Assert.Equal(1, inspection.MediaFileCount);
    }

    [Fact]
    public void Inspect_ReturnsEmptyForBlankTitleOrMissingDirectory()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "Anything.mp4"), "media");

        Assert.Empty(DownloadOutputInspector.Inspect(_directory, "  ").CompletedFiles);
        Assert.Empty(DownloadOutputInspector.Inspect(
            Path.Combine(_directory, "missing"),
            "Anything").CompletedFiles);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
