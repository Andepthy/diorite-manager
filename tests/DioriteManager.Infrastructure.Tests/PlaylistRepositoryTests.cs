using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class PlaylistRepositoryTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly string _databasePath;
    private readonly ServiceProvider _provider;

    public PlaylistRepositoryTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), $"diorite-tests-{Guid.NewGuid():N}");
        _databasePath = Path.Combine(_tempDirectory, "database", "diorite-manager.db");

        var services = new ServiceCollection();
        services.AddDioriteInfrastructure(options => options.DatabasePath = _databasePath);
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task DatabaseInitializer_AppliesMigrationAndEnablesWalMode()
    {
        var initializer = _provider.GetRequiredService<DatabaseInitializer>();
        await initializer.InitializeAsync();

        Assert.True(File.Exists(_databasePath));

        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using var dbContext = await factory.CreateDbContextAsync();

        var journalMode = await dbContext.Database
            .SqlQueryRaw<string>("PRAGMA journal_mode;")
            .ToListAsync();

        Assert.Contains(journalMode, mode => string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task PlaylistRepository_CrudRoundTripAndVideoOrdering()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IPlaylistRepository>();

        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var workingDir = Path.Combine(_tempDirectory, "user-videos");
        var thumbnailPath = Path.Combine(_tempDirectory, "playlist-cover.jpg");
        Directory.CreateDirectory(workingDir);
        var markerFile = Path.Combine(workingDir, "keep-me.txt");
        await File.WriteAllTextAsync(markerFile, "user data");

        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Entry1",
            WorkingDirectory = workingDir,
            SubtitleDirectory = Path.Combine(_tempDirectory, "user-subs"),
            SourceUrl = "https://www.youtube.com/playlist?list=PLTEST",
            DescriptionTemplate = "简介模板",
            TranslationPromptTemplate = "翻译提示词",
            ThumbnailPath = thumbnailPath,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await repository.AddAsync(playlist);

        // Seed two videos linked to the playlist in reverse insertion order to verify Position sorting.
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var video1 = new Video
            {
                Id = Guid.NewGuid(),
                Platform = "YouTube",
                ExternalId = "vid-001",
                Title = "First Episode",
                Duration = TimeSpan.FromHours(1)
            };
            var video2 = new Video
            {
                Id = Guid.NewGuid(),
                Platform = "YouTube",
                ExternalId = "vid-002",
                Title = "Second Episode",
                Duration = TimeSpan.FromMinutes(45)
            };

            db.Videos.AddRange(video1, video2);
            db.PlaylistItems.AddRange(
                new PlaylistItem
                {
                    Id = Guid.NewGuid(),
                    PlaylistId = playlist.Id,
                    VideoId = video2.Id,
                    Code = "02",
                    Position = 2,
                    Status = PlaylistItemStatus.NotDownloaded,
                    AddedAtUtc = now
                },
                new PlaylistItem
                {
                    Id = Guid.NewGuid(),
                    PlaylistId = playlist.Id,
                    VideoId = video1.Id,
                    Code = "01",
                    Position = 1,
                    Status = PlaylistItemStatus.Completed,
                    AddedAtUtc = now
                });

            await db.SaveChangesAsync();
        }

        Assert.True(await repository.ExistsByNameAsync("ENTRY1"));
        Assert.False(await repository.ExistsByNameAsync("ENTRY1", excludeId: playlist.Id));

        var summaries = await repository.GetSummariesAsync();
        var summary = Assert.Single(summaries);
        Assert.Equal(2, summary.VideoCount);
        Assert.Equal(thumbnailPath, summary.ThumbnailPath);

        var loaded = await repository.GetByIdWithItemsAsync(playlist.Id);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Items.Count);
        Assert.Equal(["01", "02"], loaded.Items.Select(i => i.Code).ToArray());

        loaded.Name = "Entry1 Renamed";
        loaded.UpdatedAtUtc = now.AddMinutes(5);
        await repository.UpdateAsync(loaded);

        var reloaded = await repository.GetByIdWithItemsAsync(playlist.Id);
        Assert.Equal("Entry1 Renamed", reloaded!.Name);

        // Deleting a playlist removes only DB records and MUST NOT touch disk files.
        Assert.True(await repository.DeleteAsync(playlist.Id));
        Assert.False(await repository.DeleteAsync(playlist.Id));
        Assert.Null(await repository.GetByIdWithItemsAsync(playlist.Id));
        Assert.True(File.Exists(markerFile));
    }

    [Fact]
    public async Task ApplySyncAsync_AppendsOnlyNewEntriesAndPreservesExistingData()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IPlaylistRepository>();
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Sync playlist",
            SourceUrl = "https://www.youtube.com/playlist?list=PLSYNC",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        await repository.AddAsync(playlist);

        var existingVideo = new Video
        {
            Id = Guid.NewGuid(),
            Platform = Video.DefaultPlatform,
            ExternalId = "vid-001",
            Title = "Original title",
            Duration = TimeSpan.FromHours(1)
        };
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Videos.Add(existingVideo);
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = playlist.Id,
                VideoId = existingVideo.Id,
                Code = "01",
                Position = 1,
                Status = PlaylistItemStatus.Completed,
                AddedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        var entries = new[]
        {
            new PlaylistSyncEntry("vid-001", "Updated title", null, "https://example.test/1", null),
            new PlaylistSyncEntry("vid-002", "Second", TimeSpan.FromSeconds(90), "https://example.test/2", "https://example.test/t2.jpg"),
            new PlaylistSyncEntry("vid-002", "Duplicate second", TimeSpan.FromSeconds(91), null, null),
            new PlaylistSyncEntry("vid-003", "Third", TimeSpan.FromSeconds(120), "https://example.test/3", null)
        };
        var syncedAt = now.AddMinutes(10);
        var thumbnailPath = Path.Combine(_tempDirectory, "thumb.jpg");

        var first = await repository.ApplySyncAsync(
            playlist.Id,
            Video.DefaultPlatform,
            entries,
            thumbnailPath,
            syncedAt);

        Assert.True(first.PlaylistFound);
        Assert.Equal(2, first.AddedCount);
        Assert.Equal(3, first.TotalItemCount);
        var loaded = await repository.GetByIdWithItemsAsync(playlist.Id);
        Assert.NotNull(loaded);
        Assert.Equal(["01", "02", "03"], loaded!.Items.Select(item => item.Code).ToArray());
        Assert.Equal(PlaylistItemStatus.Completed, loaded.Items.ElementAt(0).Status);
        Assert.Equal(thumbnailPath, loaded.ThumbnailPath);
        Assert.Equal(syncedAt, loaded.LastSyncedAtUtc);
        var updatedExisting = loaded.Items.Single(item => item.VideoId == existingVideo.Id).Video!;
        Assert.Equal("Updated title", updatedExisting.Title);
        Assert.Equal(TimeSpan.FromHours(1), updatedExisting.Duration);
        Assert.Equal(syncedAt, updatedExisting.MetadataUpdatedAtUtc);
        Assert.Equal(TimeSpan.FromSeconds(90), loaded.Items.ElementAt(1).Video!.Duration);
        var summaryAfterSync = Assert.Single(await repository.GetSummariesAsync());
        Assert.Equal(thumbnailPath, summaryAfterSync.ThumbnailPath);
        Assert.Equal(3, summaryAfterSync.VideoCount);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(3, await db.Videos.CountAsync());
        }

        var second = await repository.ApplySyncAsync(
            playlist.Id,
            Video.DefaultPlatform,
            entries,
            null,
            syncedAt.AddMinutes(1));

        Assert.True(second.PlaylistFound);
        Assert.Equal(0, second.AddedCount);
        Assert.Equal(3, second.TotalItemCount);
        var afterSecondSync = await repository.GetByIdWithItemsAsync(playlist.Id);
        Assert.Equal(thumbnailPath, afterSecondSync!.ThumbnailPath);
        Assert.Equal(syncedAt.AddMinutes(1), afterSecondSync.LastSyncedAtUtc);

        var missing = await repository.ApplySyncAsync(
            Guid.NewGuid(),
            Video.DefaultPlatform,
            [],
            null,
            syncedAt);
        Assert.False(missing.PlaylistFound);
    }

    [Fact]
    public async Task UpdateVideoDetailsAsync_PersistsRawMetadataAndReplacesChapters()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IPlaylistRepository>();
        var now = new DateTimeOffset(2026, 12, 22, 5, 30, 0, TimeSpan.Zero);
        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = "Metadata playlist",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        await repository.AddAsync(playlist);

        var video = new Video
        {
            Id = Guid.NewGuid(),
            ExternalId = "details-video",
            Title = "Before refresh",
            Url = "https://www.youtube.com/watch?v=details-video"
        };
        var item = new PlaylistItem
        {
            Id = Guid.NewGuid(),
            PlaylistId = playlist.Id,
            VideoId = video.Id,
            Code = "01",
            Position = 1,
            AddedAtUtc = now
        };
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Videos.Add(video);
            db.PlaylistItems.Add(item);
            await db.SaveChangesAsync();
        }

        var description = "第一行\r\n第二行 {not-a-placeholder}";
        var details = new VideoDetailsUpdate(
            "After refresh",
            TimeSpan.FromSeconds(95),
            "https://www.youtube.com/watch?v=details-video",
            description,
            new DateOnly(2024, 2, 29),
            [
                new VideoChapterUpdate("Opening", TimeSpan.Zero, TimeSpan.FromSeconds(10)),
                new VideoChapterUpdate("Main", TimeSpan.FromSeconds(10), null)
            ]);
        var updatedAt = now.AddMinutes(10);

        Assert.True(await repository.UpdateVideoDetailsAsync(playlist.Id, item.Id, details, updatedAt));

        var loaded = await repository.GetByIdWithItemsAsync(playlist.Id);
        var loadedVideo = Assert.Single(loaded!.Items).Video!;
        Assert.Equal("After refresh", loadedVideo.Title);
        Assert.Equal(TimeSpan.FromSeconds(95), loadedVideo.Duration);
        Assert.Equal(description, loadedVideo.Description);
        Assert.Equal(new DateOnly(2024, 2, 29), loadedVideo.PublishedDate);
        Assert.Equal(updatedAt, loadedVideo.DetailsUpdatedAtUtc);
        Assert.Equal(updatedAt, loadedVideo.MetadataUpdatedAtUtc);
        Assert.Equal(updatedAt, loaded.UpdatedAtUtc);
        Assert.Collection(
            loadedVideo.Chapters.OrderBy(chapter => chapter.Position),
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

        var replacement = details with
        {
            Description = string.Empty,
            PublishedDate = null,
            Chapters = [new VideoChapterUpdate("Only chapter", TimeSpan.FromMinutes(3), null)]
        };
        var secondUpdatedAt = updatedAt.AddMinutes(1);
        Assert.True(await repository.UpdateVideoDetailsAsync(playlist.Id, item.Id, replacement, secondUpdatedAt));

        var reloaded = await repository.GetByIdWithItemsAsync(playlist.Id);
        var reloadedVideo = Assert.Single(reloaded!.Items).Video!;
        Assert.Equal(string.Empty, reloadedVideo.Description);
        Assert.Null(reloadedVideo.PublishedDate);
        var onlyChapter = Assert.Single(reloadedVideo.Chapters);
        Assert.Equal("Only chapter", onlyChapter.Title);
        Assert.Equal(TimeSpan.FromMinutes(3), onlyChapter.StartTime);
        Assert.Equal(secondUpdatedAt, reloadedVideo.DetailsUpdatedAtUtc);

        Assert.False(await repository.UpdateVideoDetailsAsync(
            Guid.NewGuid(),
            item.Id,
            details,
            secondUpdatedAt.AddMinutes(1)));
    }
}
