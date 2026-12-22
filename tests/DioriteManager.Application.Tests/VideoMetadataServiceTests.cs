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
