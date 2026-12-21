using DioriteManager.Application.Processes;
using DioriteManager.Infrastructure.Tools;

namespace DioriteManager.Infrastructure.Tests;

public sealed class YtDlpAdapterTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-ytdlp-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task GetPlaylistAsync_UsesExpectedArgumentsAndParsesFlatPlaylist()
    {
        Directory.CreateDirectory(_tempDirectory);
        var executablePath = Path.Combine(_tempDirectory, "yt-dlp.exe");
        File.WriteAllText(executablePath, string.Empty);
        const string json = """
            {
              "title": "Fixture playlist",
              "thumbnail": "https://example.test/playlist.jpg",
              "entries": [
                {
                  "id": "abc",
                  "title": "First video",
                  "duration": 90,
                  "url": "https://www.youtube.com/watch?v=abc",
                  "thumbnails": [
                    { "url": "https://example.test/small.jpg" },
                    { "url": "https://example.test/large.jpg" }
                  ]
                },
                { "id": "abc", "title": "Duplicate" },
                { "id": "def", "title": "" }
              ]
            }
            """;
        var runner = new StubProcessRunner(new ProcessRunResult(
            ProcessRunStatus.Completed,
            0,
            json,
            string.Empty,
            TimeSpan.FromMilliseconds(25),
            false,
            false));
        var adapter = new YtDlpAdapter(runner);

        var info = await adapter.GetPlaylistAsync(
            "https://www.youtube.com/playlist?list=PLTEST",
            executablePath);

        Assert.NotNull(runner.LastRequest);
        Assert.Equal(executablePath, runner.LastRequest!.FileName);
        Assert.Contains("--flat-playlist", runner.LastRequest.Arguments);
        Assert.Contains("--skip-download", runner.LastRequest.Arguments);
        Assert.Contains("--dump-single-json", runner.LastRequest.Arguments);
        Assert.Equal("https://www.youtube.com/playlist?list=PLTEST", runner.LastRequest.Arguments[^1]);
        Assert.Equal("--", runner.LastRequest.Arguments[^2]);
        Assert.Equal("Fixture playlist", info.Title);
        Assert.Equal("https://example.test/playlist.jpg", info.ThumbnailUrl);
        Assert.Equal(2, info.Entries.Count);
        Assert.Equal("abc", info.Entries[0].ExternalId);
        Assert.Equal(TimeSpan.FromSeconds(90), info.Entries[0].Duration);
        Assert.Equal("https://example.test/large.jpg", info.Entries[0].ThumbnailUrl);
        Assert.Equal("(未知标题)", info.Entries[1].Title);
        Assert.Null(info.Entries[1].Duration);
    }

    [Fact]
    public async Task GetPlaylistAsync_NonZeroExitThrowsDiagnosticMessage()
    {
        Directory.CreateDirectory(_tempDirectory);
        var executablePath = Path.Combine(_tempDirectory, "yt-dlp.exe");
        File.WriteAllText(executablePath, string.Empty);
        var runner = new StubProcessRunner(new ProcessRunResult(
            ProcessRunStatus.Completed,
            1,
            string.Empty,
            "ERROR: unavailable",
            TimeSpan.FromMilliseconds(10),
            false,
            false));
        var adapter = new YtDlpAdapter(runner);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLTEST", executablePath));

        Assert.Contains("退出码 1", exception.Message);
        Assert.Contains("unavailable", exception.Message);
    }

    [Fact]
    public async Task GetPlaylistAsync_TimeoutThrowsTimeoutException()
    {
        Directory.CreateDirectory(_tempDirectory);
        var executablePath = Path.Combine(_tempDirectory, "yt-dlp.exe");
        File.WriteAllText(executablePath, string.Empty);
        var runner = new StubProcessRunner(new ProcessRunResult(
            ProcessRunStatus.TimedOut,
            null,
            string.Empty,
            string.Empty,
            TimeSpan.FromSeconds(1),
            false,
            false));
        var adapter = new YtDlpAdapter(runner);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            adapter.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLTEST", executablePath));
    }

    [Fact]
    public async Task GetPlaylistAsync_RejectsMissingEntriesAndInvalidUrl()
    {
        Directory.CreateDirectory(_tempDirectory);
        var executablePath = Path.Combine(_tempDirectory, "yt-dlp.exe");
        File.WriteAllText(executablePath, string.Empty);
        var runner = new StubProcessRunner(new ProcessRunResult(
            ProcessRunStatus.Completed,
            0,
            "{\"title\":\"single video\"}",
            string.Empty,
            TimeSpan.FromMilliseconds(10),
            false,
            false));
        var adapter = new YtDlpAdapter(runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.GetPlaylistAsync("file:///C:/videos/playlist.html", executablePath));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            adapter.GetPlaylistAsync("https://www.youtube.com/watch?v=abc", executablePath));
    }

    [Fact]
    public void ResolveExecutable_RejectsRelativeConfiguredPath()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => YtDlpAdapter.ResolveExecutable("yt-dlp.exe"));
        Assert.Contains("绝对路径", exception.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class StubProcessRunner(ProcessRunResult result) : IProcessRunner
    {
        public ProcessRunRequest? LastRequest { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(result);
        }

        public Task<ProcessRunResult> RunAsync(
            ProcessRunRequest request,
            Action<ProcessOutputLine>? onOutputLine,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(result);
        }
    }
}
