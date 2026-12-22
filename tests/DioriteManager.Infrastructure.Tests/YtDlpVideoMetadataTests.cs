using DioriteManager.Application.Processes;
using DioriteManager.Infrastructure.Tools;

namespace DioriteManager.Infrastructure.Tests;

public sealed class YtDlpVideoMetadataTests
{
    private const string FullMetadataJson = """
        {
          "id": "vid123",
          "title": "Fixture video",
          "duration": 3600.5,
          "webpage_url": "https://www.youtube.com/watch?v=vid123",
          "description": "First line\r\nSecond line {custom}",
          "upload_date": "20240229",
          "release_date": "20240228",
          "chapters": [
            { "start_time": 120.5, "end_time": 180, "title": "Second" },
            { "start_time": 0, "end_time": 120.5, "title": "First" },
            { "start_time": 190, "end_time": 180, "title": "  " }
          ]
        }
        """;

    [Fact]
    public async Task GetVideoMetadataAsync_UsesSingleVideoJsonArgumentsAndParsesDetails()
    {
        var runner = new StubProcessRunner(Completed(FullMetadataJson));
        var adapter = new YtDlpAdapter(runner);

        var metadata = await adapter.GetVideoMetadataAsync(
            "https://www.youtube.com/watch?v=vid123",
            FakeProcessLocator.ExecutablePath);

        Assert.NotNull(runner.LastRequest);
        Assert.Equal(FakeProcessLocator.ExecutablePath, runner.LastRequest!.FileName);
        Assert.Contains("--skip-download", runner.LastRequest.Arguments);
        Assert.Contains("--dump-single-json", runner.LastRequest.Arguments);
        Assert.Contains("--no-playlist", runner.LastRequest.Arguments);
        Assert.Contains("--no-warnings", runner.LastRequest.Arguments);
        Assert.Equal("https://www.youtube.com/watch?v=vid123", runner.LastRequest.Arguments[^1]);
        Assert.Equal("--", runner.LastRequest.Arguments[^2]);
        Assert.Equal(32_000_000, runner.LastRequest.MaxOutputCharacters);

        Assert.Equal("vid123", metadata.ExternalId);
        Assert.Equal("Fixture video", metadata.Title);
        Assert.Equal(TimeSpan.FromSeconds(3600.5), metadata.Duration);
        Assert.Equal("https://www.youtube.com/watch?v=vid123", metadata.Url);
        Assert.Equal("First line\r\nSecond line {custom}", metadata.Description);
        Assert.Equal(new DateOnly(2024, 2, 29), metadata.PublishedDate);
        Assert.Collection(
            metadata.Chapters,
            chapter =>
            {
                Assert.Equal("First", chapter.Title);
                Assert.Equal(TimeSpan.Zero, chapter.StartTime);
                Assert.Equal(TimeSpan.FromSeconds(120.5), chapter.EndTime);
            },
            chapter =>
            {
                Assert.Equal("Second", chapter.Title);
                Assert.Equal(TimeSpan.FromSeconds(120.5), chapter.StartTime);
                Assert.Equal(TimeSpan.FromSeconds(180), chapter.EndTime);
            },
            chapter =>
            {
                Assert.Equal("未命名章节", chapter.Title);
                Assert.Equal(TimeSpan.FromSeconds(190), chapter.StartTime);
                Assert.Null(chapter.EndTime);
            });
    }

    [Theory]
    [InlineData("""{"id":"v","release_date":"2023-05-06"}""", 2023, 5, 6)]
    [InlineData("""{"id":"v","upload_date":"not-a-date","release_date":"2023-05-06"}""", 2023, 5, 6)]
    [InlineData("""{"id":"v","timestamp":0}""", 1970, 1, 1)]
    public void ParseVideoMetadata_FallsBackForPublishedDate(string json, int year, int month, int day)
    {
        var metadata = YtDlpAdapter.ParseVideoMetadata(json);

        Assert.Equal(new DateOnly(year, month, day), metadata.PublishedDate);
    }

    [Fact]
    public void ParseVideoMetadata_ToleratesMissingOptionalFields()
    {
        var metadata = YtDlpAdapter.ParseVideoMetadata("""{"id":"v"}""");

        Assert.Equal("v", metadata.ExternalId);
        Assert.Equal("(未知标题)", metadata.Title);
        Assert.Null(metadata.Duration);
        Assert.Null(metadata.Url);
        Assert.Null(metadata.Description);
        Assert.Null(metadata.PublishedDate);
        Assert.Empty(metadata.Chapters);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"entries":[]}""")]
    [InlineData("""{"title":"Missing id"}""")]
    public void ParseVideoMetadata_RejectsNonVideoPayloads(string json)
    {
        Assert.Throws<InvalidDataException>(() => YtDlpAdapter.ParseVideoMetadata(json));
    }

    [Fact]
    public async Task GetVideoMetadataAsync_NonZeroExitThrowsDiagnosticMessage()
    {
        var runner = new StubProcessRunner(new ProcessRunResult(
            ProcessRunStatus.Completed,
            1,
            string.Empty,
            "ERROR: video unavailable",
            TimeSpan.FromMilliseconds(10),
            false,
            false));
        var adapter = new YtDlpAdapter(runner);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adapter.GetVideoMetadataAsync(
                "https://www.youtube.com/watch?v=gone",
                FakeProcessLocator.ExecutablePath));

        Assert.Contains("退出码 1", exception.Message);
        Assert.Contains("video unavailable", exception.Message);
    }

    [Fact]
    public async Task GetVideoMetadataAsync_TimeoutThrowsTimeoutException()
    {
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
            adapter.GetVideoMetadataAsync(
                "https://www.youtube.com/watch?v=slow",
                FakeProcessLocator.ExecutablePath));
    }

    private static ProcessRunResult Completed(string json) => new(
        ProcessRunStatus.Completed,
        0,
        json,
        string.Empty,
        TimeSpan.FromMilliseconds(20),
        false,
        false);

    private sealed class StubProcessRunner(ProcessRunResult result) : IProcessRunner
    {
        public ProcessRunRequest? LastRequest { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default) =>
            RunAsync(request, onOutputLine: null, cancellationToken);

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
