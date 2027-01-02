using System.Collections.Concurrent;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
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
            "视频标题",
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
                AudioQuality = DownloadAudioQuality.Medium,
                VideoFormatId = "137",
                AudioFormatId = "140"
            },
            @"C:\Tools\yt-dlp.exe");

        var arguments = YtDlpDownloader.BuildArguments(request);

        Assert.DoesNotContain("--newline", arguments);
        Assert.Contains("--progress", arguments);
        Assert.Contains("--no-playlist", arguments);
        Assert.Contains("--write-thumbnail", arguments);
        Assert.Contains("--convert-thumbnails", arguments);
        Assert.Contains("--write-description", arguments);
        Assert.DoesNotContain("-k", arguments);
        Assert.Contains("--", arguments);
        Assert.Equal("https://www.youtube.com/watch?v=abc", arguments[^1]);
        Assert.Equal("png", arguments[arguments.ToList().IndexOf("--convert-thumbnails") + 1]);
        var format = arguments[arguments.ToList().IndexOf("-f") + 1];
        Assert.Equal("137+140", format);
        Assert.Equal("%(id)s/%(title)s.%(ext)s", arguments[arguments.ToList().IndexOf("-o") + 1]);
    }

    [Fact]
    public void BuildArguments_AddsKeepFlagWhenIntermediateFilesAreKept()
    {
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=abc",
            "abc",
            "视频标题",
            _tempDirectory,
            new DownloadJobOptions
            {
                DownloadVideo = true,
                VideoFormatId = "137",
                AudioFormatId = "140",
                KeepIntermediateFiles = true
            },
            @"C:\Tools\yt-dlp.exe");

        var arguments = YtDlpDownloader.BuildArguments(request);

        Assert.Contains("-k", arguments);
        Assert.Equal("%(id)s/%(title)s.%(ext)s", arguments[arguments.ToList().IndexOf("-o") + 1]);
    }

    [Fact]
    public void BuildArguments_UsesSkipDownloadWhenOnlyExtrasAreSelected()
    {
        var request = new YtDlpDownloadRequest(
            "https://example.test/video",
            "id",
            "Title",
            _tempDirectory,
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = true,
                KeepIntermediateFiles = true
            },
            null);

        var arguments = YtDlpDownloader.BuildArguments(request);

        Assert.Contains("--skip-download", arguments);
        Assert.DoesNotContain("-f", arguments);
        Assert.DoesNotContain("-k", arguments);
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

        Assert.True(YtDlpDownloader.TryParseProgress(
            "\u001b[K[download]  45.5% of 1.00MiB at 1.00MiB/s ETA 00:30",
            out var afterEraseLine));
        Assert.Equal(45.5, afterEraseLine.Percent);
        Assert.Equal("0:30", afterEraseLine.EtaText);

        Assert.False(YtDlpDownloader.TryParseProgress("[download] Destination: video.mp4", out _));
    }

    [Fact]
    public void TryParseTotalBytes_ReadsSizeWithBinaryUnits()
    {
        Assert.True(YtDlpDownloader.TryParseTotalBytes(
            "[download]  45.5% of 100.00MiB at 1.00MiB/s ETA 08:30",
            out var mib));
        Assert.Equal(100L * 1024 * 1024, mib);

        Assert.True(YtDlpDownloader.TryParseTotalBytes(
            "[download]   0.0% of ~ 10.00MiB at  Unknown B/s ETA Unknown",
            out var approximate));
        Assert.Equal(10L * 1024 * 1024, approximate);

        Assert.True(YtDlpDownloader.TryParseTotalBytes(
            "\u001b[K[download] 100% of 512.00KiB in 00:01",
            out var kib));
        Assert.Equal(512L * 1024, kib);

        Assert.True(YtDlpDownloader.TryParseTotalBytes(
            "[download]  50.0% of 2.00GiB at 1.00MiB/s ETA 10:00",
            out var gib));
        Assert.Equal(2L * 1024 * 1024 * 1024, gib);

        Assert.False(YtDlpDownloader.TryParseTotalBytes("[download] Destination: video.mp4", out _));
        Assert.False(YtDlpDownloader.TryParseTotalBytes("[download] 100% of total in 00:01", out _));
    }

    [Fact]
    public async Task DownloadAsync_UsesSharedProcessRunnerReportsProgressAndFindsOutputs()
    {
        Directory.CreateDirectory(_tempDirectory);
        var downloader = new YtDlpDownloader(new ProcessRunner());
        var progress = new ConcurrentBag<YtDlpDownloadProgress>();
        var outputLines = new ConcurrentBag<ProcessOutputLine>();
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=fake-download-id",
            "fake-download-id",
            "Fixture",
            _tempDirectory,
            new DownloadJobOptions
            {
                VideoFormatId = "137",
                AudioFormatId = "140",
                KeepIntermediateFiles = true
            },
            FakeProcessLocator.ExecutablePath);

        var result = await downloader.DownloadAsync(request, progress.Add, outputLines.Add);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(3, result.OutputFileCount);
        Assert.Contains(progress, item => item.Percent == 45.5 && item.EtaText == "0:30");
        Assert.Contains(progress, item => item.Percent == 100);
        Assert.Contains(outputLines, line => line.Text.Contains("45.5%", StringComparison.Ordinal));
        Assert.DoesNotContain(outputLines, line => line.Text.Contains('\u001b'));
        var videoDirectory = Path.Combine(_tempDirectory, "fake-download-id");
        Assert.True(File.Exists(Path.Combine(videoDirectory, "Fixture.mp4")));
        Assert.True(File.Exists(Path.Combine(videoDirectory, "Fixture.png")));
        Assert.True(File.Exists(Path.Combine(videoDirectory, "Fixture.description")));
        Assert.True(File.Exists(Path.Combine(videoDirectory, "Fixture.f137.mp4")));
        Assert.True(File.Exists(Path.Combine(videoDirectory, "Fixture.f140.m4a")));
        Assert.False(File.Exists(Path.Combine(_tempDirectory, "Fixture.mp4")));
        Assert.False(File.Exists(Path.Combine(_tempDirectory, "Fixture [fake-download-id].mp4")));
    }

    [Fact]
    public async Task DownloadAsync_TracksVideoAndAudioStreamsSeparately()
    {
        Directory.CreateDirectory(_tempDirectory);
        var progress = new List<YtDlpDownloadProgress>();
        var runner = new ScriptedOutputRunner(
        [
            "[download] Destination: video.f137.mp4",
            "[download]  50.0% of 100.00MiB at 1.00MiB/s ETA 00:50",
            "[download] 100% of 100.00MiB in 00:50",
            "[download] Destination: video.f140.m4a",
            "[download]  25.0% of 10.00MiB at 1.00MiB/s ETA 00:07",
        ]);
        var downloader = new YtDlpDownloader(runner);
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=split-stream",
            "split-stream",
            "Split stream",
            _tempDirectory,
            new DownloadJobOptions
            {
                VideoFormatId = "137",
                AudioFormatId = "140",
                VideoFormatSizeBytes = 100L * 1024 * 1024,
                AudioFormatSizeBytes = 10L * 1024 * 1024
            },
            FakeProcessLocator.ExecutablePath);

        await downloader.DownloadAsync(request, progress.Add);

        // Overall progress weights the streams by their probed size: 100 MiB video vs 10 MiB audio.
        var videoProgress = progress.First(item => item.Stream == DownloadStreamKind.Video && item.VideoPercent == 50);
        Assert.Equal(50d * 100 / 110, videoProgress.Percent, 3);
        Assert.Null(videoProgress.AudioPercent);
        Assert.Equal("0:50", videoProgress.EtaText);

        var videoComplete = progress.First(item => item.Stream == DownloadStreamKind.Video && item.VideoPercent == 100);
        Assert.Equal(100d * 100 / 110, videoComplete.Percent, 3);
        Assert.Null(videoComplete.AudioPercent);

        var audioProgress = progress.Last();
        Assert.Equal(DownloadStreamKind.Audio, audioProgress.Stream);
        Assert.Equal((100d * 100 + 25d * 10) / 110, audioProgress.Percent, 3);
        Assert.Equal(100, audioProgress.VideoPercent);
        Assert.Equal(25, audioProgress.AudioPercent);
        Assert.Equal("0:07", audioProgress.EtaText);
    }

    [Fact]
    public async Task DownloadAsync_WeightsStreamsFromObservedTotalsWhenProbedSizesAreMissing()
    {
        Directory.CreateDirectory(_tempDirectory);
        var progress = new List<YtDlpDownloadProgress>();
        var runner = new ScriptedOutputRunner(
        [
            "[download] Destination: video.f137.mp4",
            "[download]  50.0% of 100.00MiB at 1.00MiB/s ETA 00:50",
            "[download] 100% of 100.00MiB in 00:50",
            "[download] Destination: video.f140.m4a",
            "[download]  25.0% of 10.00MiB at 1.00MiB/s ETA 00:07",
        ]);
        var downloader = new YtDlpDownloader(runner);
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=split-stream-no-sizes",
            "split-stream-no-sizes",
            "Split stream",
            _tempDirectory,
            new DownloadJobOptions
            {
                VideoFormatId = "137",
                AudioFormatId = "140"
            },
            FakeProcessLocator.ExecutablePath);

        await downloader.DownloadAsync(request, progress.Add);

        // Before the audio stream reports its total, the tracker falls back to equal weights.
        var videoProgress = progress.First(item => item.Stream == DownloadStreamKind.Video && item.VideoPercent == 50);
        Assert.Equal(25, videoProgress.Percent, 3);

        // Once both stream totals are known, progress switches to size weighting.
        var audioProgress = progress.Last();
        Assert.Equal(DownloadStreamKind.Audio, audioProgress.Stream);
        Assert.Equal((100d * 100 + 25d * 10) / 110, audioProgress.Percent, 3);
        Assert.Equal(100, audioProgress.VideoPercent);
        Assert.Equal(25, audioProgress.AudioPercent);
        Assert.Equal("0:07", audioProgress.EtaText);
    }

    [Fact]
    public void BuildFormatSelector_UsesExactProbedFormatIdsForNewTasks()
    {
        var both = new DownloadJobOptions { VideoFormatId = "313", AudioFormatId = "251" };
        Assert.Equal("313+251", YtDlpDownloader.BuildFormatSelector(both));

        var audioOnly = new DownloadJobOptions
        {
            IncludeVideoStream = false,
            IncludeAudioStream = true,
            VideoFormatId = "313",
            AudioFormatId = "251"
        };
        Assert.Equal("251", YtDlpDownloader.BuildFormatSelector(audioOnly));

        var videoOnly = new DownloadJobOptions
        {
            IncludeVideoStream = true,
            IncludeAudioStream = false,
            VideoFormatId = "313",
            AudioFormatId = "251"
        };
        Assert.Equal("313", YtDlpDownloader.BuildFormatSelector(videoOnly));

        var unsafeId = new DownloadJobOptions { VideoFormatId = "313+best", AudioFormatId = "251" };
        Assert.Null(YtDlpDownloader.TryBuildExplicitFormatSelector(unsafeId));
        Assert.Throws<InvalidOperationException>(() =>
            YtDlpDownloader.BuildFormatSelector(new DownloadJobOptions()));
    }

    [Fact]
    public async Task DownloadAsync_FailsWhenExpectedOutputCategoryIsMissing()
    {
        Directory.CreateDirectory(_tempDirectory);
        var downloader = new YtDlpDownloader(new ExitZeroStubRunner());
        var request = new YtDlpDownloadRequest(
            "https://www.youtube.com/watch?v=missing-output",
            "missing-output",
            "Missing output",
            _tempDirectory,
            new DownloadJobOptions
            {
                VideoFormatId = "313",
                AudioFormatId = "251"
            },
            FakeProcessLocator.ExecutablePath);

        var result = await downloader.DownloadAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Contains("缺少预期输出", result.ErrorMessage);
        Assert.Contains("视频/音频文件", result.ErrorMessage);
        Assert.Contains("缩略图", result.ErrorMessage);
        Assert.Contains("说明文件", result.ErrorMessage);
    }

    [Fact]
    public void DownloadOutputInspector_SeparatesCompletedAndPartialFilesForTheVideo()
    {
        var videoDirectory = Path.Combine(_tempDirectory, "abc");
        Directory.CreateDirectory(videoDirectory);
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.mp4"), "media");
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.f137.mp4"), "intermediate");
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.f140.m4a"), "intermediate");
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.png"), "thumb");
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.description"), "desc");
        File.WriteAllText(Path.Combine(videoDirectory, "My Video.mp4.part"), "partial");
        File.WriteAllText(Path.Combine(videoDirectory, "Other.mp4"), "other");

        var inspection = DownloadOutputInspector.Inspect(_tempDirectory, "My Video", "abc");

        Assert.Equal(3, inspection.CompletedFiles.Count);
        Assert.Single(inspection.PartialFiles);
        Assert.Equal(1, inspection.MediaFileCount);
        Assert.Equal(1, inspection.ThumbnailFileCount);
        Assert.Equal(1, inspection.DescriptionFileCount);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class ExitZeroStubRunner : DioriteManager.Application.Processes.IProcessRunner
    {
        public Task<DioriteManager.Application.Processes.ProcessRunResult> RunAsync(
            DioriteManager.Application.Processes.ProcessRunRequest request,
            CancellationToken cancellationToken = default) => RunAsync(request, null, cancellationToken);

        public Task<DioriteManager.Application.Processes.ProcessRunResult> RunAsync(
            DioriteManager.Application.Processes.ProcessRunRequest request,
            Action<DioriteManager.Application.Processes.ProcessOutputLine>? onOutputLine,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DioriteManager.Application.Processes.ProcessRunResult(
                DioriteManager.Application.Processes.ProcessRunStatus.Completed,
                0,
                string.Empty,
                string.Empty,
                TimeSpan.FromMilliseconds(1),
                false,
                false));
    }

    private sealed class ScriptedOutputRunner(IReadOnlyList<string> lines) : DioriteManager.Application.Processes.IProcessRunner
    {
        public Task<DioriteManager.Application.Processes.ProcessRunResult> RunAsync(
            DioriteManager.Application.Processes.ProcessRunRequest request,
            CancellationToken cancellationToken = default) => RunAsync(request, null, cancellationToken);

        public Task<DioriteManager.Application.Processes.ProcessRunResult> RunAsync(
            DioriteManager.Application.Processes.ProcessRunRequest request,
            Action<DioriteManager.Application.Processes.ProcessOutputLine>? onOutputLine,
            CancellationToken cancellationToken = default)
        {
            foreach (var line in lines)
            {
                onOutputLine?.Invoke(new DioriteManager.Application.Processes.ProcessOutputLine(
                    DioriteManager.Application.Processes.ProcessOutputChannel.StandardOutput,
                    line));
            }

            return Task.FromResult(new DioriteManager.Application.Processes.ProcessRunResult(
                DioriteManager.Application.Processes.ProcessRunStatus.Completed,
                0,
                string.Empty,
                string.Empty,
                TimeSpan.FromMilliseconds(1),
                false,
                false));
        }
    }
}
