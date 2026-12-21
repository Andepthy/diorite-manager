using System.Net;
using System.Net.Http.Headers;
using DioriteManager.Infrastructure.Thumbnails;

namespace DioriteManager.Infrastructure.Tests;

public sealed class HttpThumbnailDownloaderTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-thumbnail-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task DownloadAsync_WritesImageToCacheAndReturnsLocalPath()
    {
        var imageBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3 };
        using var httpClient = new HttpClient(new StubHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(imageBytes)
                {
                    Headers = { ContentType = new MediaTypeHeaderValue("image/png") }
                }
            }));
        var downloader = new HttpThumbnailDownloader(httpClient, _tempDirectory);
        var playlistId = Guid.NewGuid();

        var path = await downloader.DownloadAsync(playlistId, "https://example.test/thumb.png");

        Assert.True(File.Exists(path));
        Assert.EndsWith(".png", path);
        Assert.Equal(imageBytes, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.tmp"));
    }

    [Fact]
    public async Task DownloadAsync_RejectsNonImageResponse()
    {
        using var httpClient = new HttpClient(new StubHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not an image</html>", System.Text.Encoding.UTF8, "text/html")
            }));
        var downloader = new HttpThumbnailDownloader(httpClient, _tempDirectory);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            downloader.DownloadAsync(Guid.NewGuid(), "https://example.test/thumb"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(response);
    }
}
