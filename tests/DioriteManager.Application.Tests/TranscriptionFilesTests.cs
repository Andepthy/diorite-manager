using DioriteManager.Application.Transcription;

namespace DioriteManager.Application.Tests;

public sealed class TranscriptionFilesTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-transcription-files-{Guid.NewGuid():N}");

    [Fact]
    public void FindSourceVideo_UsesNewestSupportedMediaWithMatchingExternalId()
    {
        Directory.CreateDirectory(_directory);
        var older = Path.Combine(_directory, "Older [abc].mp4");
        var newer = Path.Combine(_directory, "Newer [abc].mkv");
        var otherVideo = Path.Combine(_directory, "Other [other].mp4");
        var sidecar = Path.Combine(_directory, "Newer [abc].description");
        var thumbnail = Path.Combine(_directory, "Newer [abc].png");
        foreach (var path in new[] { older, newer, otherVideo, sidecar, thumbnail })
        {
            File.WriteAllText(path, "fixture");
        }

        File.SetLastWriteTimeUtc(older, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(otherVideo, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc));

        var selected = TranscriptionFiles.FindSourceVideo(_directory, "abc");

        Assert.Equal(newer, selected);
    }

    [Fact]
    public void FindSourceVideo_RejectsMissingOrRelativeWorkingDirectory()
    {
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.FindSourceVideo(null, "abc"));
        Assert.Throws<InvalidOperationException>(
            () => TranscriptionFiles.FindSourceVideo("relative", "abc"));
        Assert.Null(TranscriptionFiles.FindSourceVideo(
            Path.Combine(_directory, "missing"),
            "abc"));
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
