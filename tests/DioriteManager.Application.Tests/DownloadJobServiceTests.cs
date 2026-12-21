using System.Text;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Settings;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;

namespace DioriteManager.Application.Tests;

public sealed class DownloadJobServiceTests
{
    [Fact]
    public async Task CreateDownloadJobAsync_RejectsInvalidOptionsAndDuplicateActiveTask()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader();
        var service = new DownloadJobService(repository, new StubSettings(), handler, new MemoryLogWriter());
        var seeded = repository.Seed();
        var invalid = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions
        {
            DownloadVideo = false,
            DownloadThumbnail = false,
            DownloadDescription = false
        });
        Assert.False(invalid.IsSuccess);
        Assert.Contains("至少选择", invalid.ErrorMessage);
        Assert.Empty(repository.Jobs);

        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions());
        Assert.True(created.IsSuccess);
        Assert.Equal(PlaylistItemStatus.Queued, repository.Items[seeded.ItemId].Status);

        var duplicate = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions());
        Assert.False(duplicate.IsSuccess);
        Assert.Contains("已有", duplicate.ErrorMessage);
        Assert.Single(repository.Jobs);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_RunsTaskReportsProgressAndPersistsCompletion()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader(async (request, report, cancellationToken) =>
        {
            report?.Invoke(new YtDlpDownloadProgress(45.5, "8:30"));
            await Task.Delay(350, cancellationToken);
            report?.Invoke(new YtDlpDownloadProgress(100, null));
            return new YtDlpDownloadResult(true, 0, "stdout line", "stderr line", TimeSpan.FromSeconds(1), null, 1);
        });
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions());

        var observedProgress = await WaitUntilAsync(() =>
            repository.Items[seeded.ItemId].DownloadProgressPercent == 45.5);
        var completed = await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed);

        Assert.True(observedProgress, "Expected the progress pump to persist 45.5% while the tool was running.");
        Assert.True(completed, "Expected the queued task to finish.");
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        Assert.Null(repository.Items[seeded.ItemId].DownloadProgressPercent);
        Assert.Null(repository.Items[seeded.ItemId].EtaText);
        Assert.Equal(1, handler.Calls);
        var log = logs.Get(created.JobId);
        Assert.Contains("Tool: yt-dlp", log);
        Assert.Contains("Exit code: 0", log);
        Assert.Contains("Status: Completed", log);
        Assert.Contains("stdout line", log);

        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_MarksFailedToolResultOnJobAndItem()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader((_, _, _) => Task.FromResult(new YtDlpDownloadResult(
            false, 1, string.Empty, "ERROR: network unavailable", TimeSpan.FromMilliseconds(10),
            "yt-dlp 下载失败（退出码 1）：ERROR: network unavailable", 0)));
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions());

        var failed = await WaitUntilAsync(() => repository.Jobs[created.JobId].Status == DownloadJobStatus.Failed);

        Assert.True(failed);
        Assert.Equal(PlaylistItemStatus.Failed, repository.Items[seeded.ItemId].Status);
        Assert.Contains("network unavailable", repository.Jobs[created.JobId].ErrorSummary);
        Assert.Contains("ERROR: network unavailable", logs.Get(created.JobId));
        await service.DisposeAsync();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        var timeoutAt = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < timeoutAt)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return condition();
    }

    private sealed class SeedData
    {
        public Guid PlaylistId { get; init; }
        public Guid ItemId { get; init; }
    }

    private sealed class InMemoryJobRepository : IJobRepository
    {
        private readonly Dictionary<Guid, Playlist> _playlists = [];
        public Dictionary<Guid, DownloadJob> Jobs { get; } = [];
        public Dictionary<Guid, PlaylistItem> Items { get; } = [];

        public SeedData Seed()
        {
            var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            var playlist = new Playlist
            {
                Id = Guid.NewGuid(),
                Name = "Jobs",
                WorkingDirectory = Path.GetTempPath(),
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var video = new Video { Id = Guid.NewGuid(), ExternalId = "video-job", Title = "Job video", Url = "https://www.youtube.com/watch?v=video-job" };
            var item = new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = playlist.Id,
                VideoId = video.Id,
                Code = "01",
                Position = 1,
                Status = PlaylistItemStatus.NotDownloaded,
                Video = video,
                AddedAtUtc = now
            };
            _playlists[playlist.Id] = playlist;
            Items[item.Id] = item;
            return new SeedData { PlaylistId = playlist.Id, ItemId = item.Id };
        }

        public Task<bool> HasActiveJobAsync(Guid playlistItemId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Jobs.Values.Any(job => job.PlaylistItemId == playlistItemId && job.Status is
                DownloadJobStatus.Pending or DownloadJobStatus.Queued or DownloadJobStatus.Running or DownloadJobStatus.CancelRequested));

        public Task<bool> AddAsync(DownloadJob job, CancellationToken cancellationToken = default)
        {
            if (!Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                return Task.FromResult(false);
            }

            var copy = Clone(job);
            copy.PlaylistId = item.PlaylistId;
            copy.VideoId = item.VideoId;
            copy.Status = DownloadJobStatus.Queued;
            Jobs[copy.Id] = copy;
            item.Status = PlaylistItemStatus.Queued;
            item.DownloadProgressPercent = null;
            item.EtaText = null;
            return Task.FromResult(true);
        }

        public Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Jobs.TryGetValue(id, out var job) ? Clone(job) : null);

        public Task<DownloadJobContext?> GetContextAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (!Jobs.TryGetValue(id, out var job) || !Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                return Task.FromResult<DownloadJobContext?>(null);
            }

            _playlists.TryGetValue(job.PlaylistId, out var playlist);
            return Task.FromResult<DownloadJobContext?>(playlist is null || item.Video is null
                ? null
                : new DownloadJobContext(Clone(job), playlist, item, item.Video));
        }

        public Task<IReadOnlyList<DownloadJob>> GetQueuedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadJob>>(Jobs.Values.Where(job => job.Status == DownloadJobStatus.Queued).Select(Clone).ToList());

        public Task<IReadOnlyList<DownloadJob>> GetRecentAsync(int take, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadJob>>(Jobs.Values.OrderByDescending(job => job.CreatedAtUtc).Take(take).Select(Clone).ToList());

        public Task<bool> UpdateAsync(DownloadJob job, CancellationToken cancellationToken = default)
        {
            if (!Jobs.ContainsKey(job.Id))
            {
                return Task.FromResult(false);
            }

            Jobs[job.Id] = Clone(job);
            if (Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                item.Status = job.Status switch
                {
                    DownloadJobStatus.Pending or DownloadJobStatus.Queued => PlaylistItemStatus.Queued,
                    DownloadJobStatus.Running or DownloadJobStatus.CancelRequested => PlaylistItemStatus.Downloading,
                    DownloadJobStatus.Completed => PlaylistItemStatus.Completed,
                    DownloadJobStatus.Failed => PlaylistItemStatus.Failed,
                    DownloadJobStatus.Cancelled => PlaylistItemStatus.Cancelled,
                    DownloadJobStatus.Interrupted => PlaylistItemStatus.Interrupted,
                    _ => PlaylistItemStatus.NotDownloaded
                };
                item.DownloadProgressPercent = job.Status == DownloadJobStatus.Running ? job.ProgressPercent : null;
                item.EtaText = job.Status == DownloadJobStatus.Running ? job.EtaText : null;
            }

            return Task.FromResult(true);
        }

        public Task<bool> UpdateProgressAsync(Guid jobId, double progressPercent, string? etaText, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default)
        {
            if (!Jobs.TryGetValue(jobId, out var job) || job.Status != DownloadJobStatus.Running)
            {
                return Task.FromResult(false);
            }

            job.ProgressPercent = progressPercent;
            job.EtaText = etaText;
            if (Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                item.DownloadProgressPercent = progressPercent;
                item.EtaText = etaText;
            }

            return Task.FromResult(true);
        }

        public Task<int> MarkInterruptedAsync(DateTimeOffset timestampUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);

        private static DownloadJob Clone(DownloadJob source) => new()
        {
            Id = source.Id,
            PlaylistId = source.PlaylistId,
            PlaylistItemId = source.PlaylistItemId,
            VideoId = source.VideoId,
            Status = source.Status,
            CreatedAtUtc = source.CreatedAtUtc,
            StartedAtUtc = source.StartedAtUtc,
            FinishedAtUtc = source.FinishedAtUtc,
            ProgressPercent = source.ProgressPercent,
            EtaText = source.EtaText,
            ErrorSummary = source.ErrorSummary,
            LogPath = source.LogPath,
            AttemptNumber = source.AttemptNumber,
            Options = new DownloadJobOptions
            {
                DownloadVideo = source.Options.DownloadVideo,
                DownloadThumbnail = source.Options.DownloadThumbnail,
                DownloadDescription = source.Options.DownloadDescription,
                IncludeVideoStream = source.Options.IncludeVideoStream,
                VideoCodec = source.Options.VideoCodec,
                VideoQuality = source.Options.VideoQuality,
                IncludeAudioStream = source.Options.IncludeAudioStream,
                AudioCodec = source.Options.AudioCodec,
                AudioQuality = source.Options.AudioQuality
            }
        };
    }

    private sealed class StubDownloader : IYtDlpDownloader
    {
        private readonly Func<YtDlpDownloadRequest, Action<YtDlpDownloadProgress>?, CancellationToken, Task<YtDlpDownloadResult>> _handler;
        public int Calls { get; private set; }

        public StubDownloader() : this((_, _, _) => throw new InvalidOperationException("No download expected in this test."))
        {
        }

        public StubDownloader(Func<YtDlpDownloadRequest, Action<YtDlpDownloadProgress>?, CancellationToken, Task<YtDlpDownloadResult>> handler)
        {
            _handler = handler;
        }

        public Task<YtDlpDownloadResult> DownloadAsync(YtDlpDownloadRequest request, Action<YtDlpDownloadProgress>? onProgress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return _handler(request, onProgress, cancellationToken);
        }
    }

    private sealed class StubSettings : IAppSettingsService
    {
        public string SettingsFilePath => "mem://settings";
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(AppSettings.Default);
        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MemoryLogWriter : IJobLogWriter
    {
        private readonly Dictionary<string, StringBuilder> _logs = [];

        public string GetLogPath(Guid jobId) => $"mem://jobs/{jobId:N}.log";

        public Task AppendAsync(string logPath, string content, CancellationToken cancellationToken = default)
        {
            if (!_logs.TryGetValue(logPath, out var builder))
            {
                builder = new StringBuilder();
                _logs[logPath] = builder;
            }

            builder.Append(content);
            return Task.CompletedTask;
        }

        public string Get(Guid jobId) => _logs.TryGetValue(GetLogPath(jobId), out var builder) ? builder.ToString() : string.Empty;
    }
}
