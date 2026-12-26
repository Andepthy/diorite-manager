using DioriteManager.Application.Playlists;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;

namespace DioriteManager.Application.Tests;

public class PlaylistServiceTests
{
    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class InMemoryPlaylistRepository : IPlaylistRepository
    {
        private readonly List<Playlist> _items = [];

        public Task<IReadOnlyList<PlaylistSummary>> GetSummariesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<PlaylistSummary> summaries = _items
                .OrderBy(p => p.CreatedAtUtc)
                .Select(p => new PlaylistSummary(
                    p.Id,
                    p.Name,
                    p.Items.Count,
                    p.LastSyncedAtUtc,
                    p.CreatedAtUtc,
                    p.UpdatedAtUtc,
                    p.ThumbnailPath))
                .ToList();
            return Task.FromResult(summaries);
        }

        public Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_items.FirstOrDefault(p => p.Id == id));
        }

        public Task<bool> ExistsByNameAsync(string normalizedName, Guid? excludeId = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exists = _items.Any(p =>
                (!excludeId.HasValue || p.Id != excludeId.Value) &&
                string.Equals(p.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(exists);
        }

        public Task AddAsync(Playlist playlist, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _items.Add(playlist);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Playlist playlist, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = _items.FindIndex(p => p.Id == playlist.Id);
            if (index >= 0)
            {
                _items[index] = playlist;
            }
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var removed = _items.RemoveAll(p => p.Id == id) > 0;
            return Task.FromResult(removed);
        }

        public Task<PlaylistSyncStoreResult> ApplySyncAsync(
            Guid playlistId,
            string platform,
            IReadOnlyList<PlaylistSyncEntry> entries,
            string? thumbnailPath,
            DateTimeOffset syncedAtUtc,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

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

    [Fact]
    public async Task CreatePlaylistAsync_TrimsAndPersistsValidPlaylist()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var service = new PlaylistService(new InMemoryPlaylistRepository(), clock);
        var tempDir = Path.GetTempPath();

        var result = await service.CreatePlaylistAsync(new PlaylistInput(
            Name: "  Minecraft Survival  ",
            WorkingDirectory: $"  {tempDir}  ",
            SubtitleDirectory: tempDir,
            SourceUrl: "https://www.youtube.com/playlist?list=PL123",
            DescriptionTemplate: "模板内容",
            TranslationPromptTemplate: "翻译提示词"));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("Minecraft Survival", result.Value!.Name);
        Assert.Equal(tempDir, result.Value.WorkingDirectory);
        Assert.Equal(clock.Current, result.Value.CreatedAtUtc);
        Assert.Equal(clock.Current, result.Value.UpdatedAtUtc);
    }

    [Fact]
    public async Task CreatePlaylistAsync_RejectsInvalidFieldsAndDuplicateName()
    {
        var service = new PlaylistService(new InMemoryPlaylistRepository());

        var invalid = await service.CreatePlaylistAsync(new PlaylistInput(
            Name: "   ",
            WorkingDirectory: "relative",
            SourceUrl: "invalid-url"));

        Assert.False(invalid.IsSuccess);
        Assert.True(invalid.FieldErrors.ContainsKey(PlaylistService.NameField));
        Assert.True(invalid.FieldErrors.ContainsKey(PlaylistService.WorkingDirectoryField));
        Assert.True(invalid.FieldErrors.ContainsKey(PlaylistService.SourceUrlField));

        var first = await service.CreatePlaylistAsync(new PlaylistInput(
            "Series A",
            SourceUrl: "https://www.youtube.com/playlist?list=PLA"));
        Assert.True(first.IsSuccess);

        var duplicate = await service.CreatePlaylistAsync(new PlaylistInput(
            "series a",
            SourceUrl: "https://www.youtube.com/playlist?list=PLB"));
        Assert.False(duplicate.IsSuccess);
        Assert.True(duplicate.FieldErrors.ContainsKey(PlaylistService.NameField));
    }

    [Fact]
    public async Task CreateAndUpdatePlaylist_RequireYouTubeUrl()
    {
        var service = new PlaylistService(new InMemoryPlaylistRepository());

        var create = await service.CreatePlaylistAsync(new PlaylistInput("No URL"));

        Assert.False(create.IsSuccess);
        Assert.Contains("YouTube URL", create.FieldErrors[PlaylistService.SourceUrlField]);

        var created = await service.CreatePlaylistAsync(new PlaylistInput(
            "Has URL",
            SourceUrl: "https://www.youtube.com/playlist?list=PLVALID"));
        Assert.True(created.IsSuccess);
        var update = await service.UpdatePlaylistAsync(
            created.Value!.Id,
            new PlaylistInput("Has URL", SourceUrl: "   "));
        Assert.False(update.IsSuccess);
        Assert.Contains("YouTube URL", update.FieldErrors[PlaylistService.SourceUrlField]);
    }

    [Fact]
    public async Task UpdatePlaylistAsync_AllowsKeepingSameNameAndUpdatesTimestamp()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var service = new PlaylistService(new InMemoryPlaylistRepository(), clock);

        var created = await service.CreatePlaylistAsync(new PlaylistInput(
            "Series A",
            SourceUrl: "https://www.youtube.com/playlist?list=PLA"));
        Assert.True(created.IsSuccess);

        clock.Current = clock.Current.AddMinutes(30);
        var updated = await service.UpdatePlaylistAsync(created.Value!.Id, new PlaylistInput(
            Name: "Series A",
            SourceUrl: "https://www.youtube.com/playlist?list=PLA",
            DescriptionTemplate: "新简介模板"));

        Assert.True(updated.IsSuccess);
        Assert.Equal("新简介模板", updated.Value!.DescriptionTemplate);
        Assert.Equal(clock.Current, updated.Value.UpdatedAtUtc);
    }

    [Fact]
    public async Task UpdatePlaylistAsync_ReturnsFailureWhenPlaylistMissing()
    {
        var service = new PlaylistService(new InMemoryPlaylistRepository());
        var result = await service.UpdatePlaylistAsync(Guid.NewGuid(), new PlaylistInput(
            "Missing",
            SourceUrl: "https://www.youtube.com/playlist?list=PLA"));

        Assert.False(result.IsSuccess);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task DeletePlaylistAsync_HandlesMissingAndExistingIds()
    {
        var service = new PlaylistService(new InMemoryPlaylistRepository());
        var missing = await service.DeletePlaylistAsync(Guid.NewGuid());
        Assert.False(missing.IsSuccess);

        var created = await service.CreatePlaylistAsync(new PlaylistInput(
            "Temp Series",
            SourceUrl: "https://www.youtube.com/playlist?list=PLA"));
        var deleted = await service.DeletePlaylistAsync(created.Value!.Id);
        Assert.True(deleted.IsSuccess);
        Assert.Empty(await service.GetPlaylistsAsync());
    }

    [Fact]
    public async Task Operations_PropagateCancellationToken()
    {
        var service = new PlaylistService(new InMemoryPlaylistRepository());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.GetPlaylistsAsync(cts.Token));
    }
}
