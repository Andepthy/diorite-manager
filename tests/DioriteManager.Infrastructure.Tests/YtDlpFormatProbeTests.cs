using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
using DioriteManager.Infrastructure.Tools;

namespace DioriteManager.Infrastructure.Tests;

public sealed class YtDlpFormatProbeTests
{
    private const string FormatsJson = """
    {
      "title": "Format probe fixture",
      "formats": [
        { "format_id": "602", "ext": "mp4", "vcodec": "vp09.00.10.08", "acodec": "none", "height": 144, "fps": 13, "tbr": 78.54, "protocol": "m3u8_native" },
        { "format_id": "313", "ext": "webm", "vcodec": "vp9", "acodec": "none", "height": 2160, "fps": 25, "tbr": 13466.33, "filesize": 1610612736, "protocol": "https" },
        { "format_id": "401", "ext": "mp4", "vcodec": "av01.0.12M.08", "acodec": "none", "height": 2160, "fps": 25, "tbr": 9024.96, "protocol": "https" },
        { "format_id": "137", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "height": 1080, "fps": 25, "tbr": 3038.38, "protocol": "https" },
        { "format_id": "248", "ext": "webm", "vcodec": "vp9", "acodec": "none", "height": 1080, "fps": 25, "tbr": 1158.34, "protocol": "https" },
        { "format_id": "18", "ext": "mp4", "vcodec": "avc1.42001E", "acodec": "mp4a.40.2", "height": 360, "fps": 25, "tbr": 500, "protocol": "https" },
        { "format_id": "233", "ext": "mp4", "vcodec": "none", "acodec": "mp4a.40.5", "protocol": "m3u8_native" },
        { "format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 129.50, "asr": 44100, "filesize_approx": 132120576, "protocol": "https" },
        { "format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 128.93, "asr": 48000, "protocol": "https" }
      ]
    }
    """;

    [Fact]
    public async Task GetVideoFormatsAsync_UsesMetadataOnlyArgumentsAndParsesRealWorldFields()
    {
        var runner = new StubProcessRunner(FormatsJson);
        var adapter = new YtDlpAdapter(runner);

        var catalog = await adapter.GetVideoFormatsAsync(
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            FakeProcessLocator.ExecutablePath);

        Assert.NotNull(runner.LastRequest);
        Assert.Contains("--skip-download", runner.LastRequest!.Arguments);
        Assert.Contains("--dump-single-json", runner.LastRequest.Arguments);
        Assert.Contains("--no-playlist", runner.LastRequest.Arguments);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", runner.LastRequest.Arguments[^1]);
        Assert.Equal("Format probe fixture", catalog.Title);

        Assert.Equal(["313", "401", "137", "248"], catalog.VideoFormats.Select(format => format.FormatId).ToArray());
        Assert.Equal(["vp9", "av01", "avc1"], catalog.VideoFormats.Select(format => format.Codec).Take(3).ToArray());
        Assert.All(catalog.VideoFormats, format => Assert.NotEqual("602", format.FormatId));
        Assert.DoesNotContain(catalog.VideoFormats, format => format.FormatId == "18");
        var video313 = catalog.VideoFormats.Single(format => format.FormatId == "313");
        Assert.Equal(1610612736L, video313.FileSizeBytes);
        Assert.False(video313.IsFileSizeApproximate);
        Assert.Null(catalog.VideoFormats.Single(format => format.FormatId == "137").FileSizeBytes);

        Assert.Equal(["140", "251"], catalog.AudioFormats.Select(format => format.FormatId).ToArray());
        Assert.Equal(["mp4a", "opus"], catalog.AudioFormats.Select(format => format.Codec).ToArray());
        Assert.Equal(129.50, catalog.AudioFormats[0].BitrateKbps);
        Assert.Equal(132120576L, catalog.AudioFormats[0].FileSizeBytes);
        Assert.True(catalog.AudioFormats[0].IsFileSizeApproximate);
        Assert.Null(catalog.AudioFormats[1].FileSizeBytes);
        Assert.All(catalog.AudioFormats, format => Assert.NotEqual("233", format.FormatId));
    }

    [Fact]
    public void ParseFormats_RejectsNonObjectAndMissingFormatsPayload()
    {
        Assert.Throws<InvalidDataException>(() => YtDlpAdapter.ParseFormats("[]"));
        Assert.Throws<InvalidDataException>(() => YtDlpAdapter.ParseFormats("{\"title\":\"x\"}"));
    }

    [Fact]
    public void ParseFormats_FallsBackToNonHttpSeparateFormatsWhenNoDirectFormatsExist()
    {
        const string json = """
        {
          "formats": [
            { "format_id": "hls-v", "ext": "mp4", "vcodec": "avc1.4D401E", "acodec": "none", "height": 720, "fps": 30, "tbr": 1200, "protocol": "m3u8_native" },
            { "format_id": "hls-a", "ext": "mp4", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 96, "protocol": "m3u8_native" }
          ]
        }
        """;

        var catalog = YtDlpAdapter.ParseFormats(json);

        Assert.Equal("hls-v", Assert.Single(catalog.VideoFormats).FormatId);
        Assert.Equal("hls-a", Assert.Single(catalog.AudioFormats).FormatId);
    }

    private sealed class StubProcessRunner(string output) : IProcessRunner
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
            return Task.FromResult(new ProcessRunResult(
                ProcessRunStatus.Completed,
                0,
                output,
                string.Empty,
                TimeSpan.FromMilliseconds(1),
                false,
                false));
        }
    }
}
