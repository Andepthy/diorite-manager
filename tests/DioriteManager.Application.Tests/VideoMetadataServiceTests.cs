using DioriteManager.Application.Playlists;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Synchronization;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Application.Tests;

public sealed class VideoMetadataServiceTests
{
    private static readonly DateTimeOffset UpdatedAt =
        new(2026, 12, 22, 5, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task RefreshVideoMetadataAsync_ProbesAndPersistsCompleteMetadata()
    {
        var itemId = Guid.NewGuid();
        var playlist = CreatePlaylist(itemId, "https://www.youtube.com/watch?v=old");
        var repository = new FakeRepository(playlist);
        var probe = new StubProbe(new YtDlpVideoMetadata(
            "new",
            "Updated title",
            TimeSpan.FromSeconds(61),
            "https://www.youtube.com/watch?v=new",
            "Original first line\nOriginal second line",
            new DateOnly(2024, 2, 29),
            [
                new YtDlpVideoChapter("Opening", TimeSpan.Zero, TimeSpan.FromSeconds(10)),
                new YtDlpVideoChapter("Main", TimeSpan.FromSeconds(10), null)
            ]));
        var service = new VideoMetadataService(
            repository,
            probe,
            new StubSettingsService(new AppSettings { YtDlpPath = @"C:\tools\yt-dlp.exe" }),
            new FixedTimeProvider(UpdatedAt));

        var result = await service.RefreshVideoMetadataAsync(playlist.Id, itemId);

        Assert.True(result.IsSuccess);
        Assert.Equal("https://www.youtube.com/watch?v=old", probe.LastVideoUrl);
        Assert.Equal(@"C:\tools\yt-dlp.exe", probe.LastConfiguredPath);
        Assert.NotNull(repository.LastUpdate);
        Assert.Equal("Updated title", repository.LastUpdate!.Title);
        Assert.Equal("Original first line\nOriginal second line", repository.LastUpdate.Description);
        Assert.Equal(new DateOnly(2024, 2, 29), repository.LastUpdate.PublishedDate);
        Assert.Equal(UpdatedAt, repository.LastUpdateAtUtc);

        var video = Assert.Single(result.Value!.Items);
        Assert.Equal("Updated title", video.Title);
        Assert.Equal(TimeSpan.FromSeconds(61), video.Duration);
        Assert.Equal("Original first line\nOriginal second line", video.Description);
        Assert.Equal(new DateOnly(2024, 2, 29), video.PublishedDate);
        Assert.Equal(UpdatedAt, video.DetailsUpdatedAtUtc);
        Assert.Collection(
            video.Chapters!,
            chapter =>
            {
                Assert.Equal("Opening", chapter.Title);
                Assert.Equal(TimeSpan.Zero, chapter.StartTime);
                Assert.Equal(TimeSpan.FromSeconds(10), chapter.EndTime);
            },
            chapter =>
            {
                Assert.Equal("Main", chapter.Title);
                Assert.Equal(TimeSpan.FromSeconds(10), chapter.StartTime);
                Assert.Null(chapter.EndTime);
            });
    }

    [Fact]
    public async Task RefreshVideoMetadataAsync_RejectsVideoWithoutUrlWithoutCallingProbe()
    {
        var itemId = Guid.NewGuid();
        var playlist = CreatePlaylist(itemId, url: null);
        var probe = new StubProbe(null);
        var service = new VideoMetadataService(
            new FakeRepository(playlist),
            probe,
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));

        var result = await service.RefreshVideoMetadataAsync(playlist.Id, itemId);

        Assert.False(result.IsSuccess);
        Assert.Contains("缺少可用的 URL", result.ErrorMessage);
        Assert.Equal(0, probe.CallCount);
    }

    [Fact]
    public async Task RefreshVideoMetadataAsync_ConvertsProbeFailureIntoVisibleFailure()
    {
        var itemId = Guid.NewGuid();
        var playlist = CreatePlaylist(itemId, "https://www.youtube.com/watch?v=abc");
        var repository = new FakeRepository(playlist);
        var service = new VideoMetadataService(
            repository,
            new StubProbe(null, error: new InvalidOperationException("network unavailable")),
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));

        var result = await service.RefreshVideoMetadataAsync(playlist.Id, itemId);

        Assert.False(result.IsSuccess);
        Assert.Contains("network unavailable", result.ErrorMessage);
        Assert.Null(repository.LastUpdate);
    }

    [Fact]
    public async Task RefreshVideoMetadataAsync_PropagatesCancellation()
    {
        var itemId = Guid.NewGuid();
        var playlist = CreatePlaylist(itemId, "https://www.youtube.com/watch?v=abc");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = new VideoMetadataService(
            new FakeRepository(playlist),
            new StubProbe(null, throwForCancellation: true),
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.RefreshVideoMetadataAsync(playlist.Id, itemId, cancellation.Token));
    }

    [Fact]
    public async Task PopulateMissingMetadataAsync_UpdatesOnlyVideosWithoutDetailsAndReportsProgress()
    {
        var detailedItemId = Guid.NewGuid();
        var playlist = CreatePlaylist(detailedItemId, "https://www.youtube.com/watch?v=detailed");
        playlist.Items.Single().Video!.DetailsUpdatedAtUtc = UpdatedAt.AddDays(-1);
        var missingItemId = AddItem(playlist, "https://www.youtube.com/watch?v=missing", position: 2);
        var probe = new StubProbe(new YtDlpVideoMetadata(
            "missing",
            "Fetched title",
            TimeSpan.FromSeconds(75),
            "https://www.youtube.com/watch?v=missing",
            "Fetched description",
            new DateOnly(2025, 1, 2),
            [new YtDlpVideoChapter("Intro", TimeSpan.Zero, TimeSpan.FromSeconds(5))]));
        var service = new VideoMetadataService(
            new FakeRepository(playlist),
            probe,
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));
        var progress = new List<PlaylistDetailDto>();

        var result = await service.PopulateMissingMetadataAsync(playlist.Id, progress.Add);

        Assert.Equal(new VideoMetadataPopulateResult(1, 1, 0), result);
        Assert.Equal(1, probe.CallCount);
        Assert.Equal("https://www.youtube.com/watch?v=missing", probe.LastVideoUrl);
        var detail = Assert.Single(progress);
        var updated = Assert.Single(detail.Items, item => item.ItemId == missingItemId);
        Assert.Equal("Fetched description", updated.Description);
        Assert.Equal(UpdatedAt, updated.DetailsUpdatedAtUtc);
        var untouched = Assert.Single(detail.Items, item => item.ItemId == detailedItemId);
        Assert.Equal(UpdatedAt.AddDays(-1), untouched.DetailsUpdatedAtUtc);
        Assert.Equal("Old title", untouched.Title);
    }

    [Fact]
    public async Task PopulateMissingMetadataAsync_StopsAfterTwoConsecutiveFailures()
    {
        var firstItemId = Guid.NewGuid();
        var playlist = CreatePlaylist(firstItemId, "https://www.youtube.com/watch?v=one");
        AddItem(playlist, "https://www.youtube.com/watch?v=two", position: 2);
        AddItem(playlist, "https://www.youtube.com/watch?v=three", position: 3);
        var probe = new StubProbe(null, error: new InvalidOperationException("network unavailable"));
        var service = new VideoMetadataService(
            new FakeRepository(playlist),
            probe,
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));

        var result = await service.PopulateMissingMetadataAsync(playlist.Id);

        Assert.Equal(3, result.MissingCount);
        Assert.Equal(0, result.UpdatedCount);
        Assert.Equal(2, result.FailedCount);
        Assert.Contains("network unavailable", result.ErrorMessage);
        Assert.Equal(2, probe.CallCount);
    }

    [Fact]
    public async Task RefreshVideoMetadataAsync_DescribesExceptionWithoutMessage()
    {
        var itemId = Guid.NewGuid();
        var playlist = CreatePlaylist(itemId, "https://www.youtube.com/watch?v=abc");
        var service = new VideoMetadataService(
            new FakeRepository(playlist),
            new StubProbe(null, error: new InvalidOperationException("   ")),
            new StubSettingsService(AppSettings.Default),
            new FixedTimeProvider(UpdatedAt));

        var result = await service.RefreshVideoMetadataAsync(playlist.Id, itemId);

        Assert.False(result.IsSuccess);
        Assert.Contains("InvalidOperationException", result.ErrorMessage);
        Assert.Contains("HRESULT", result.ErrorMessage);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage?.Split('：').Last()));
    }

    private static Playlist CreatePlaylist(Guid itemId, string? url)
    {
        var video = new Video
        {
            Id = Guid.NewGuid(),
            ExternalId = "old",
            Title = "Old title",
            Duration = TimeSpan.FromSeconds(10),
            Url = url
        };
        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Test playlist",
            CreatedAtUtc = UpdatedAt.AddHours(-1),
            UpdatedAtUtc = UpdatedAt.AddHours(-1)
        };
        playlist.Items.Add(new PlaylistItem
        {
            Id = itemId,
            PlaylistId = playlist.Id,
            VideoId = video.Id,
            Video = video,
            Code = "01",
            Position = 1
        });
        return playlist;
    }

    private static Guid AddItem(Playlist playlist, string url, int position)
    {
        var video = new Video
        {
            Id = Guid.NewGuid(),
            ExternalId = $"video-{position}",
            Title = "Thumbnail title",
            Duration = TimeSpan.FromSeconds(20),
            Url = url
        };
        var itemId = Guid.NewGuid();
        playlist.Items.Add(new PlaylistItem
        {
            Id = itemId,
            PlaylistId = playlist.Id,
            VideoId = video.Id,
            Video = video,
            Code = position.ToString("00"),
            Position = position
        });
        return itemId;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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

    private sealed class StubProbe(
        YtDlpVideoMetadata? result,
        bool throwForCancellation = false,
        Exception? error = null) : IYtDlpVideoMetadataProbe
    {
        public int CallCount { get; private set; }
        public string? LastVideoUrl { get; private set; }
        public string? LastConfiguredPath { get; private set; }

        public Task<YtDlpVideoMetadata> GetVideoMetadataAsync(
            string videoUrl,
            string? configuredExecutablePath,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastVideoUrl = videoUrl;
            LastConfiguredPath = configuredExecutablePath;
            if (throwForCancellation)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (error is not null)
            {
                throw error;
            }

            if (result is null)
            {
                throw new InvalidOperationException("Unexpected metadata probe call.");
            }

            return Task.FromResult(result);
        }
    }

    private sealed class FakeRepository(Playlist playlist) : IPlaylistRepository
    {
        public VideoDetailsUpdate? LastUpdate { get; private set; }
        public DateTimeOffset? LastUpdateAtUtc { get; private set; }

        public Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Playlist?>(playlist.Id == id ? playlist : null);

        public Task<bool> UpdateVideoDetailsAsync(
            Guid playlistId,
            Guid itemId,
            VideoDetailsUpdate details,
            DateTimeOffset updatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            var video = playlist.Items.FirstOrDefault(item => item.Id == itemId)?.Video;
            if (video is null)
            {
                return Task.FromResult(false);
            }

            LastUpdate = details;
            LastUpdateAtUtc = updatedAtUtc;
            video.Title = details.Title;
            video.Duration = details.Duration;
            video.Url = details.Url;
            video.Description = details.Description;
            video.PublishedDate = details.PublishedDate;
            video.DetailsUpdatedAtUtc = updatedAtUtc;
            video.MetadataUpdatedAtUtc = updatedAtUtc;
            video.Chapters = details.Chapters
                .Select((chapter, index) => new VideoChapter
                {
                    Id = Guid.NewGuid(),
                    VideoId = video.Id,
                    Position = index,
                    Title = chapter.Title,
                    StartTime = chapter.StartTime,
                    EndTime = chapter.EndTime
                })
                .ToList();
            return Task.FromResult(true);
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

        public Task<PlaylistSyncStoreResult> ApplySyncAsync(
            Guid playlistId,
            string platform,
            IReadOnlyList<PlaylistSyncEntry> entries,
            string? thumbnailPath,
            DateTimeOffset syncedAtUtc,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> UpdateItemMetadataAsync(
            Guid playlistId,
            Guid itemId,
            string? customCode,
            string? customPlaceholder,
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
}
