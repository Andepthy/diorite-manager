using System.Collections.Concurrent;
using DioriteManager.Application.Downloads;
using DioriteManager.Core.Jobs;
using DioriteManager.Infrastructure.Downloads;
using DioriteManager.Infrastructure.Processes;

namespace DioriteManager.Infrastructure.Tests;

public sealed class YtDlpDownloaderTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-download-tests-{Guid.NewGuid():N}");

    [Fact]
    public void BuildArguments_UsesExpectedOptionsForVideoAndExtras()
    {
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=abc",
            "abc",
            _tempDirectory,
            new DownloadJobOptions
            {
                DownloadVideo = true,
                DownloadThumbnail = true,
                DownloadDescription = true,
                IncludeVideoStream = true,
                VideoCodec = DownloadVideoCodec.Av01,
                VideoQuality = DownloadVideoQuality.FullHd1080p60,
                IncludeAudioStream = true,
                AudioCodec = DownloadAudioCodec.Opus,
                AudioQuality = DownloadAudioQuality.Medium
            },
            @"C:\Tools\yt-dlp.exe");

        var arguments = YtDlpDownloader.BuildArguments(request);

        Assert.Contains("--newline", arguments);
        Assert.Contains("--progress", arguments);
        Assert.Contains("--no-playlist", arguments);
        Assert.Contains("--write-thumbnail", arguments);
        Assert.Contains("--convert-thumbnails", arguments);
        Assert.Contains("--write-description", arguments);
        Assert.Contains("--", arguments);
        Assert.Equal("https://www.youtube.com/watch?v=abc", arguments[^1]);
        Assert.Equal("png", arguments[arguments.ToList().IndexOf("--convert-thumbnails") + 1]);
        var format = arguments[arguments.ToList().IndexOf("-f") + 1];
        Assert.Contains("vcodec^=av01", format);
        Assert.Contains("height<=1080", format);
        Assert.Contains("fps>=50", format);
        Assert.Contains("acodec^=opus", format);
    }

    [Fact]
    public void BuildArguments_UsesSkipDownloadWhenOnlyExtrasAreSelected()
    {
        var request = new YtDlpDownloadRequest(
            "https://example.test/video",
            "id",
            _tempDirectory,
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = true
            },
            null);

        var arguments = YtDlpDownloader.BuildArguments(request);

        Assert.Contains("--skip-download", arguments);
        Assert.DoesNotContain("-f", arguments);
        Assert.Contains("--write-description", arguments);
        Assert.DoesNotContain("--write-thumbnail", arguments);
    }

    [Fact]
    public void TryParseProgress_ReadsPercentAndNormalizedEta()
    {
        Assert.True(YtDlpDownloader.TryParseProgress(
            "[download]  45.5% of 1.00MiB at 1.00MiB/s ETA 08:30",
            out var progress));
        Assert.Equal(45.5, progress.Percent);
        Assert.Equal("8:30", progress.EtaText);

        Assert.True(YtDlpDownloader.TryParseProgress(
            "[download] 100% of 1.00MiB in 00:01",
            out var complete));
        Assert.Equal(100, complete.Percent);
        Assert.Null(complete.EtaText);

        Assert.False(YtDlpDownloader.TryParseProgress("[download] Destination: video.mp4", out _));
    }

    [Fact]
    public async Task DownloadAsync_UsesSharedProcessRunnerReportsProgressAndFindsOutputs()
    {
        Directory.CreateDirectory(_tempDirectory);
        var downloader = new YtDlpDownloader(new ProcessRunner());
        var progress = new ConcurrentBag<YtDlpDownloadProgress>();
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=fake-download-id",
            "fake-download-id",
            _tempDirectory,
            new DownloadJobOptions(),
            FakeProcessLocator.ExecutablePath);

        var result = await downloader.DownloadAsync(request, progress.Add);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, result.ExitCode);
        Assert.True(result.OutputFileCount >= 1);
        Assert.Contains(progress, item => item.Percent == 45.5 && item.EtaText == "0:30");
        Assert.Contains(progress, item => item.Percent == 100);
        Assert.True(File.Exists(Path.Combine(_tempDirectory, "Fixture [fake-download-id].mp4")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
