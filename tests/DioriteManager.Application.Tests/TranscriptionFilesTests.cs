using DioriteManager.Application.Transcription;

namespace DioriteManager.Application.Tests;

public sealed class TranscriptionFilesTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-transcription-files-{Guid.NewGuid():N}");

    [Fact]
    public void FindSourceVideo_UsesNewestSupportedTitleMatchedMedia()
    {
        var videoDirectory = Path.Combine(_directory, "abc");
        Directory.CreateDirectory(videoDirectory);
        var older = Path.Combine(videoDirectory, "Video.mp4");
        var newer = Path.Combine(videoDirectory, "Video.mkv");
        var otherVideo = Path.Combine(videoDirectory, "Other.mp4");
        var sidecar = Path.Combine(videoDirectory, "Video.description");
        var thumbnail = Path.Combine(videoDirectory, "Video.png");
        var intermediate = Path.Combine(videoDirectory, "Video.f137.mp4");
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
    public void FindSourceVideo_SanitizesTitleAndDoesNotUseLegacyRootFiles()
    {
        var videoDirectory = Path.Combine(_directory, "abc");
        Directory.CreateDirectory(videoDirectory);
        var titleFile = Path.Combine(videoDirectory, "A ⧸ B：C.mp4");
        var legacyFile = Path.Combine(_directory, "Legacy [abc].mkv");
        var oldTitleFile = Path.Combine(_directory, "A ⧸ B：C.mp4");
        File.WriteAllText(titleFile, "fixture");
        File.WriteAllText(legacyFile, "fixture");
        File.WriteAllText(oldTitleFile, "fixture");

        Assert.Equal(titleFile, TranscriptionFiles.FindSourceVideo(_directory, "A / B:C", "abc"));
        Assert.Null(TranscriptionFiles.FindSourceVideo(_directory, "Legacy", "abc"));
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
