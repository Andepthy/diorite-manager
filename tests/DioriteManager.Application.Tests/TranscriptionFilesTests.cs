using DioriteManager.Application.Transcription;

namespace DioriteManager.Application.Tests;

public sealed class TranscriptionFilesTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-transcription-files-{Guid.NewGuid():N}");

    [Fact]
    public void FindSourceVideo_UsesNewestSupportedTitleMatchedMedia()
    {
        Directory.CreateDirectory(_directory);
        var older = Path.Combine(_directory, "Video.mp4");
        var newer = Path.Combine(_directory, "Video.mkv");
        var otherVideo = Path.Combine(_directory, "Other.mp4");
        var sidecar = Path.Combine(_directory, "Video.description");
        var thumbnail = Path.Combine(_directory, "Video.png");
        var intermediate = Path.Combine(_directory, "Video.f137.mp4");
        foreach (var path in new[] { older, newer, otherVideo, sidecar, thumbnail, intermediate })
        {
            File.WriteAllText(path, "fixture");
        }

        File.SetLastWriteTimeUtc(older, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(otherVideo, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(intermediate, new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc));

        var selected = TranscriptionFiles.FindSourceVideo(_directory, "Video", "abc");

        Assert.Equal(newer, selected);
    }

    [Fact]
    public void FindSourceVideo_SanitizesTitleAndFallsBackToLegacyIdTaggedFiles()
    {
        Directory.CreateDirectory(_directory);
        var titleFile = Path.Combine(_directory, "A ⧸ B：C.mp4");
        var legacyFile = Path.Combine(_directory, "Legacy [abc].mkv");
        File.WriteAllText(titleFile, "fixture");
        File.WriteAllText(legacyFile, "fixture");

        Assert.Equal(titleFile, TranscriptionFiles.FindSourceVideo(_directory, "A / B:C", "abc"));
        Assert.Equal(legacyFile, TranscriptionFiles.FindSourceVideo(_directory, "Legacy", "abc"));
    }

    [Fact]
    public void FindSourceVideo_RejectsMissingOrRelativeWorkingDirectory()
    {
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.FindSourceVideo(null, "Video", "abc"));
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.FindSourceVideo("relative", "Video", "abc"));
        Assert.Null(TranscriptionFiles.FindSourceVideo(
            Path.Combine(_directory, "missing"),
            "Video",
            "abc"));
        Assert.Null(TranscriptionFiles.FindSourceVideo(_directory, "  ", "abc"));
    }

    [Fact]
    public void GetEnglishSubtitlePath_RequiresAbsoluteDirectoryAndSafeCode()
    {
        Directory.CreateDirectory(_directory);
        Assert.Equal(
            Path.Combine(_directory, "01.srt"),
            TranscriptionFiles.GetEnglishSubtitlePath(_directory, "01"));
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.GetEnglishSubtitlePath(null, "01"));
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.GetEnglishSubtitlePath("relative", "01"));
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.GetEnglishSubtitlePath(_directory, "bad/name"));
    }

    [Fact]
    public void StagingDirectory_IsPerJobAndCleanedAfterUse()
    {
        var jobId = Guid.NewGuid();
        var first = TranscriptionFiles.CreateStagingDirectory(jobId);
        File.WriteAllText(Path.Combine(first, "partial.srt"), "partial");
        var recreated = TranscriptionFiles.CreateStagingDirectory(jobId);

        Assert.Equal(first, recreated);
        Assert.Empty(Directory.EnumerateFiles(recreated));

        TranscriptionFiles.TryDeleteStagingDirectory(jobId);
        Assert.False(Directory.Exists(first));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
