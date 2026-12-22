using DioriteManager.Application.Settings;
using DioriteManager.Application.Synchronization;
using DioriteManager.Application.Thumbnails;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;

namespace DioriteManager.Application.Tests;

public sealed class PlaylistSyncServiceTests
{
    private static Playlist CreatePlaylist(string? sourceUrl = "https://www.youtube.com/playlist?list=PLTEST") =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "Sync test",
            SourceUrl = sourceUrl,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

    [Fact]
    public async Task SyncPlaylistAsync_UsesConfiguredToolAndReturnsThumbnailWarning()
    {
        var playlist = CreatePlaylist();
        var repository = new StubPlaylistRepository(playlist, addedCount: 2, totalCount: 2);
        var settings = new StubSettingsService(new AppSettings { YtDlpPath = "C:\\Tools\\yt-dlp.exe" });
        var adapter = new StubYtDlpAdapter(new YtDlpPlaylistInfo(
            "Fixture",
            "http://127.0.0.1:61123/thumb.png",
            [
                new YtDlpPlaylistEntry("one", "First", TimeSpan.FromSeconds(60), "https://example.test/1", null),
                new YtDlpPlaylistEntry("two", "Second", TimeSpan.FromSeconds(120), "https://example.test/2", null)
            ]));
        var thumbnailer = new StubThumbnailDownloader(new HttpRequestException("network unavailable"));
        var service = new PlaylistSyncService(repository, adapter, settings, thumbnailer);

        var result = await service.SyncPlaylistAsync(playlist.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.AddedCount);
        Assert.Equal(2, result.TotalItemCount);
        Assert.Contains("缩略图", result.WarningMessage);
        Assert.Equal("https://www.youtube.com/playlist?list=PLTEST", adapter.LastSourceUrl);
        Assert.Equal("C:\\Tools\\yt-dlp.exe", adapter.LastConfiguredPath);
        Assert.Equal(["one", "two"], repository.LastEntries!.Select(entry => entry.ExternalId).ToArray());
        Assert.Null(repository.LastThumbnailPath);
    }

    [Fact]
    public async Task SyncPlaylistAsync_PersistsDownloadedThumbnailPath()
    {
        var playlist = CreatePlaylist();
        var repository = new StubPlaylistRepository(playlist, addedCount: 1, totalCount: 1);
        var settings = new StubSettingsService(AppSettings.Default);
        var adapter = new StubYtDlpAdapter(new YtDlpPlaylistInfo(
            "Fixture",
            "https://example.test/thumb.jpg",
            [new YtDlpPlaylistEntry("one", "First", null, null, null)]));
        var thumbnailer = new StubThumbnailDownloader(localPath: "C:\\Cache\\thumb.jpg");
        var service = new PlaylistSyncService(repository, adapter, settings, thumbnailer);

        var result = await service.SyncPlaylistAsync(playlist.Id);

        Assert.True(result.IsSuccess);
        Assert.Null(result.WarningMessage);
        Assert.Equal("C:\\Cache\\thumb.jpg", repository.LastThumbnailPath);
    }

    [Fact]
    public async Task SyncPlaylistAsync_ReturnsFailureWithoutUrlAndDoesNotStartTool()
    {
        var playlist = CreatePlaylist(sourceUrl: null);
        var adapter = new StubYtDlpAdapter(new YtDlpPlaylistInfo(null, null, []));
        var service = new PlaylistSyncService(
            new StubPlaylistRepository(playlist, 0, 0),
            adapter,
            new StubSettingsService(AppSettings.Default),
            new StubThumbnailDownloader(localPath: "unused"));

        var result = await service.SyncPlaylistAsync(playlist.Id);

        Assert.False(result.IsSuccess);
        Assert.Contains("YouTube URL", result.ErrorMessage);
        Assert.Equal(0, adapter.CallCount);
    }

    [Fact]
    public async Task SyncPlaylistAsync_PropagatesCancellationWithoutFailureResult()
    {
        var playlist = CreatePlaylist();
        var adapter = new StubYtDlpAdapter(new YtDlpPlaylistInfo(null, null, [])) { ThrowCancellation = true };
        var service = new PlaylistSyncService(
            new StubPlaylistRepository(playlist, 0, 0),
            adapter,
            new StubSettingsService(AppSettings.Default),
            new StubThumbnailDownloader(localPath: "unused"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.SyncPlaylistAsync(playlist.Id, cancellation.Token));
    }

    private sealed class StubPlaylistRepository(
        Playlist? playlist,
        int addedCount,
        int totalCount) : IPlaylistRepository
    {
        public IReadOnlyList<PlaylistSyncEntry>? LastEntries { get; private set; }
        public string? LastThumbnailPath { get; private set; }

        public Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(playlist is not null && playlist.Id == id ? playlist : null);
        }

        public Task<PlaylistSyncStoreResult> ApplySyncAsync(
            Guid playlistId,
            string platform,
            IReadOnlyList<PlaylistSyncEntry> entries,
            string? thumbnailPath,
            DateTimeOffset syncedAtUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastEntries = entries;
            LastThumbnailPath = thumbnailPath;
            return Task.FromResult(new PlaylistSyncStoreResult(true, addedCount, totalCount));
        }

        public Task<IReadOnlyList<PlaylistSummary>> GetSummariesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> ExistsByNameAsync(string normalizedName, Guid? excludeId = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task AddAsync(Playlist value, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(Playlist value, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> UpdateItemMetadataAsync(
            Guid playlistId,
            Guid itemId,
            string? customCode,
            string? customPlaceholder,
            DateTimeOffset updatedAtUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> UpdateVideoDetailsAsync(
            Guid playlistId,
            Guid itemId,
            DioriteManager.Core.Videos.VideoDetailsUpdate details,
            DateTimeOffset updatedAtUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> UpdateItemStatusAsync(
            Guid playlistId,
            Guid itemId,
            PlaylistItemStatus status,
            DateTimeOffset updatedAtUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> RemoveItemAsync(
            Guid playlistId,
            Guid itemId,
            DateTimeOffset updatedAtUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubSettingsService(AppSettings settings) : IAppSettingsService
    {
        public string SettingsFilePath => "mem://settings.json";

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(settings);
        }

        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubYtDlpAdapter(YtDlpPlaylistInfo result) : IYtDlpAdapter
    {
        public int CallCount { get; private set; }
        public string? LastSourceUrl { get; private set; }
        public string? LastConfiguredPath { get; private set; }
        public bool ThrowCancellation { get; init; }

        public Task<YtDlpPlaylistInfo> GetPlaylistAsync(
            string sourceUrl,
            string? configuredExecutablePath,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastSourceUrl = sourceUrl;
            LastConfiguredPath = configuredExecutablePath;
            if (ThrowCancellation)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return Task.FromResult(result);
        }
    }

    private sealed class StubThumbnailDownloader : IThumbnailDownloader
    {
        private readonly string? _localPath;
        private readonly Exception? _exception;

        public StubThumbnailDownloader(string localPath)
        {
            _localPath = localPath;
        }

        public StubThumbnailDownloader(Exception exception)
        {
            _exception = exception;
        }

        public Task<string> DownloadAsync(Guid playlistId, string thumbnailUrl, CancellationToken cancellationToken = default)
        {
            if (_exception is not null)
            {
                return Task.FromException<string>(_exception);
            }

            return Task.FromResult(_localPath!);
        }
    }
}
