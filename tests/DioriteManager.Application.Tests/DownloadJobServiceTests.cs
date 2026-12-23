using System.Text;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Processes;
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

        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());
        Assert.True(created.IsSuccess);
        Assert.Equal(PlaylistItemStatus.Queued, repository.Items[seeded.ItemId].Status);
        var queuedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(created.JobId, queuedStep.JobId);
        Assert.Equal(JobStepType.Download, queuedStep.StepType);
        Assert.Equal(JobStepStatus.Queued, queuedStep.Status);

        var duplicate = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());
        Assert.False(duplicate.IsSuccess);
        Assert.Contains("已有", duplicate.ErrorMessage);
        Assert.Single(repository.Jobs);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task CreateDownloadJobAsync_RequiresFormatsChosenFromProbe()
    {
        var repository = new InMemoryJobRepository();
        var service = new DownloadJobService(repository, new StubSettings(), new StubDownloader(), new MemoryLogWriter());
        var seeded = repository.Seed();

        var result = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, new DownloadJobOptions());

        Assert.False(result.IsSuccess);
        Assert.Contains("格式", result.ErrorMessage);
        Assert.Empty(repository.Jobs);
        var unsafeSelector = await service.CreateDownloadJobAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new DownloadJobOptions { VideoFormatId = "137+best", AudioFormatId = "140" });
        Assert.False(unsafeSelector.IsSuccess);
        Assert.Contains("格式", unsafeSelector.ErrorMessage);
        Assert.Empty(repository.Jobs);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_RunsTaskReportsProgressAndPersistsCompletion()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader(async (request, report, output, cancellationToken) =>
        {
            report?.Invoke(new YtDlpDownloadProgress(45.5, "8:30"));
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, "stdout line"));
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardError, "stderr line"));
            await Task.Delay(350, cancellationToken);
            report?.Invoke(new YtDlpDownloadProgress(100, null));
            return new YtDlpDownloadResult(true, 0, "stdout line", "stderr line", TimeSpan.FromSeconds(1), null, 1);
        });
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());

        var observedProgress = await WaitUntilAsync(() =>
            repository.Items[seeded.ItemId].DownloadProgressPercent == 45.5);
        var streamedBeforeCompletion = await WaitUntilAsync(() =>
            logs.Get(created.JobId).Contains("[stdout] stdout line"));
        var completed = await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed);

        Assert.True(observedProgress, "Expected the progress pump to persist 45.5% while the tool was running.");
        Assert.True(streamedBeforeCompletion, "Expected stdout to be appended while the tool was still running.");
        Assert.True(completed, "Expected the queued task to finish.");
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        Assert.Null(repository.Items[seeded.ItemId].DownloadProgressPercent);
        Assert.Null(repository.Items[seeded.ItemId].EtaText);
        Assert.Equal(1, handler.Calls);
        var log = logs.Get(created.JobId);
        Assert.Contains("Tool: yt-dlp", log);
        Assert.Contains("Exit code: 0", log);
        Assert.Contains("Status: Completed", log);
        Assert.Contains("[stdout] stdout line", log);
        Assert.Contains("[stderr] stderr line", log);

        var completedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(JobStepStatus.Succeeded, completedStep.Status);
        Assert.Equal(0, completedStep.ExitCode);
        Assert.NotNull(completedStep.LogPath);
        Assert.Contains("Step ID:", logs.GetAt(completedStep.LogPath!));
        Assert.Contains("Status: Succeeded", logs.GetAt(completedStep.LogPath!));
        Assert.Contains("[stdout] stdout line", logs.GetAt(completedStep.LogPath!));

        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_MarksFailedToolResultOnJobAndItem()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader((_, _, _, _) => Task.FromResult(new YtDlpDownloadResult(
            false, 1, string.Empty, "ERROR: network unavailable", TimeSpan.FromMilliseconds(10),
            "yt-dlp 下载失败（退出码 1）：ERROR: network unavailable", 0)));
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());

        var failed = await WaitUntilAsync(() => repository.Jobs[created.JobId].Status == DownloadJobStatus.Failed);

        Assert.True(failed);
        Assert.Equal(PlaylistItemStatus.Failed, repository.Items[seeded.ItemId].Status);
        Assert.Contains("network unavailable", repository.Jobs[created.JobId].ErrorSummary);
        Assert.Contains("ERROR: network unavailable", logs.Get(created.JobId));
        var failedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(JobStepStatus.Failed, failedStep.Status);
        Assert.Equal(1, failedStep.ExitCode);
        Assert.Contains("network unavailable", failedStep.ErrorSummary);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task CancelRunningJobAndRetry_PreservesOldAttemptAndCompletesNewAttempt()
    {
        var repository = new InMemoryJobRepository();
        var calls = 0;
        var handler = new StubDownloader(async (_, report, _, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            report?.Invoke(new YtDlpDownloadProgress(100, null));
            return new YtDlpDownloadResult(true, 0, string.Empty, string.Empty, TimeSpan.FromMilliseconds(5), null, 1);
        });
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());
        Assert.True(await WaitUntilAsync(() => repository.Jobs[created.JobId].Status == DownloadJobStatus.Running));

        var cancelled = await service.CancelJobAsync(created.JobId);

        Assert.True(cancelled.IsSuccess);
        Assert.True(await WaitUntilAsync(() => repository.Jobs[created.JobId].Status == DownloadJobStatus.Cancelled));
        Assert.Equal(PlaylistItemStatus.Cancelled, repository.Items[seeded.ItemId].Status);

        var retried = await service.RetryJobAsync(created.JobId);

        Assert.True(retried.IsSuccess, retried.ErrorMessage);
        Assert.Equal(2, retried.AttemptNumber);
        Assert.NotEqual(created.JobId, retried.JobId);
        Assert.True(await WaitUntilAsync(() => repository.Jobs[retried.JobId].Status == DownloadJobStatus.Completed));
        Assert.Equal(DownloadJobStatus.Cancelled, repository.Jobs[created.JobId].Status);
        Assert.Equal(created.JobId, repository.Jobs[retried.JobId].RetryOfJobId);
        Assert.Equal(2, repository.Jobs.Count);
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        Assert.Equal(2, repository.Steps.Count);
        Assert.Equal(JobStepStatus.Cancelled, Assert.Single(
            repository.Steps.Values, step => step.JobId == created.JobId).Status);
        Assert.Equal(JobStepStatus.Succeeded, Assert.Single(
            repository.Steps.Values, step => step.JobId == retried.JobId).Status);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_AnnotatesInterruptedJobWithOutputInspectionWithoutMarkingItComplete()
    {
        var repository = new InMemoryJobRepository();
        var workingDirectory = Path.Combine(Path.GetTempPath(), $"diorite-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        await File.WriteAllTextAsync(Path.Combine(workingDirectory, "Video [video-job].mp4"), "candidate output");
        await File.WriteAllTextAsync(Path.Combine(workingDirectory, "Video [video-job].mp4.part"), "partial");
        try
        {
            var seeded = repository.Seed(workingDirectory);
            var jobId = Guid.NewGuid();
            repository.Jobs[jobId] = new DownloadJob
            {
                Id = jobId,
                PlaylistId = seeded.PlaylistId,
                PlaylistItemId = seeded.ItemId,
                VideoId = repository.Items[seeded.ItemId].VideoId,
                Status = DownloadJobStatus.Running,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                StartedAtUtc = DateTimeOffset.UtcNow,
                Options = ValidOptions()
            };
            repository.Items[seeded.ItemId].Status = PlaylistItemStatus.Downloading;

            var service = new DownloadJobService(repository, new StubSettings(), new StubDownloader(), new MemoryLogWriter());
            await service.InitializeAsync();

            var recovered = repository.Jobs[jobId];
            Assert.Equal(DownloadJobStatus.Interrupted, recovered.Status);
            Assert.True(recovered.RecoveryChecked);
            Assert.Contains("1 个候选输出文件", recovered.ErrorSummary);
            Assert.Contains("1 个未完成临时文件", recovered.ErrorSummary);
            Assert.Equal(PlaylistItemStatus.Interrupted, repository.Items[seeded.ItemId].Status);
            await service.DisposeAsync();
        }
        finally
        {
            Directory.Delete(workingDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task CancelQueuedJob_MarksCancelledWithoutStartingTool()
    {
        var repository = new InMemoryJobRepository();
        var handler = new StubDownloader();
        var service = new DownloadJobService(repository, new StubSettings(), handler, new MemoryLogWriter());
        var seeded = repository.Seed();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());

        var cancelled = await service.CancelJobAsync(created.JobId);

        Assert.True(cancelled.IsSuccess);
        Assert.Equal(DownloadJobStatus.Cancelled, repository.Jobs[created.JobId].Status);
        Assert.Equal(PlaylistItemStatus.Cancelled, repository.Items[seeded.ItemId].Status);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(JobStepStatus.Cancelled, Assert.Single(repository.Steps.Values).Status);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task RemoveJobAsync_RejectsActiveJobsAndRemovesFinishedJobWithItsSteps()
    {
        var repository = new InMemoryJobRepository();
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            new StubDownloader(),
            new MemoryLogWriter());
        var seeded = repository.Seed();
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemId,
            AttemptNumber = 2,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Options = ValidOptions()
        };
        var step = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Download,
            Sequence = 0,
            Status = JobStepStatus.Queued,
            ToolName = "yt-dlp"
        };
        Assert.True(await repository.AddAsync(job, step));

        repository.Jobs[job.Id].Status = DownloadJobStatus.Running;
        var active = await service.RemoveJobAsync(job.Id);
        Assert.False(active.IsSuccess);
        Assert.Contains("已经结束", active.ErrorMessage);
        Assert.True(repository.Jobs.ContainsKey(job.Id));

        repository.Jobs[job.Id].Status = DownloadJobStatus.Failed;
        var removed = await service.RemoveJobAsync(job.Id);
        Assert.True(removed.IsSuccess);
        Assert.Equal(2, removed.AttemptNumber);
        Assert.Empty(repository.Jobs);
        Assert.Empty(repository.Steps);

        var missing = await service.RemoveJobAsync(job.Id);
        Assert.False(missing.IsSuccess);
        Assert.Contains("未找到", missing.ErrorMessage);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_CapsStreamedOutputWithoutFailingTheDownload()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var oversizedLine = new string('x', DownloadJobService.MaxStreamedOutputCharacters + 1);
        var handler = new StubDownloader((_, _, output, _) =>
        {
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, oversizedLine));
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, "after-limit"));
            return Task.FromResult(new YtDlpDownloadResult(true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, 1));
        });
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateDownloadJobAsync(seeded.PlaylistId, seeded.ItemId, ValidOptions());

        var completed = await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed);

        Assert.True(completed);
        var log = logs.Get(created.JobId);
        Assert.Contains("output truncated", log);
        Assert.DoesNotContain("after-limit", log);
        Assert.True(log.Length < DownloadJobService.MaxStreamedOutputCharacters + 2_000);
        await service.DisposeAsync();
    }

    private static DownloadJobOptions ValidOptions() => new()
    {
        VideoFormatId = "137",
        AudioFormatId = "140"
    };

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
        public Dictionary<Guid, JobStep> Steps { get; } = [];

        public SeedData Seed(string? workingDirectory = null)
        {
            var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            var playlist = new Playlist
            {
                Id = Guid.NewGuid(),
                Name = "Jobs",
                WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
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

        public Task<bool> AddAsync(
            DownloadJob job,
            JobStep? initialStep = null,
            CancellationToken cancellationToken = default)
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
            if (initialStep is not null)
            {
                Steps[initialStep.Id] = Clone(initialStep);
            }

            item.Status = PlaylistItemStatus.Queued;
            item.DownloadProgressPercent = null;
            item.EtaText = null;
            return Task.FromResult(true);
        }

        public Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Jobs.TryGetValue(id, out var job) ? Clone(job) : null);

        public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (!Jobs.TryGetValue(id, out var job) ||
                job.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
                    DownloadJobStatus.Running or DownloadJobStatus.CancelRequested)
            {
                return Task.FromResult(false);
            }

            Jobs.Remove(id);
            foreach (var stepId in Steps.Values.Where(step => step.JobId == id).Select(step => step.Id).ToList())
            {
                Steps.Remove(stepId);
            }

            return Task.FromResult(true);
        }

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

        public Task<IReadOnlyList<DownloadJobSummary>> GetRecentSummariesAsync(int take, CancellationToken cancellationToken = default)
        {
            var summaries = Jobs.Values
                .OrderByDescending(job => job.CreatedAtUtc)
                .Take(take)
                .Select(job =>
                {
                    Items.TryGetValue(job.PlaylistItemId, out var item);
                    _playlists.TryGetValue(job.PlaylistId, out var playlist);
                    return new DownloadJobSummary(
                        job.Id,
                        job.PlaylistId,
                        job.PlaylistItemId,
                        job.VideoId,
                        item?.Video?.Title ?? string.Empty,
                        playlist?.Name ?? string.Empty,
                        item?.Code ?? string.Empty,
                        job.Status,
                        job.AttemptNumber,
                        job.ExitCode,
                        job.ProgressPercent,
                        job.EtaText,
                        job.ErrorSummary,
                        job.LogPath,
                        job.CreatedAtUtc,
                        job.StartedAtUtc,
                        job.FinishedAtUtc,
                        job.RetryOfJobId);
                })
                .ToList();
            return Task.FromResult<IReadOnlyList<DownloadJobSummary>>(summaries);
        }

        public Task<int> GetMaxAttemptNumberAsync(Guid playlistItemId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Jobs.Values.Where(job => job.PlaylistItemId == playlistItemId)
                .Select(job => job.AttemptNumber).DefaultIfEmpty(0).Max());

        public Task<IReadOnlyList<DownloadJob>> GetInterruptedPendingRecoveryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadJob>>(Jobs.Values
                .Where(job => job.Status == DownloadJobStatus.Interrupted && !job.RecoveryChecked)
                .Select(Clone).ToList());

        public Task<bool> UpdateAsync(
            DownloadJob job,
            JobStep? step = null,
            CancellationToken cancellationToken = default)
        {
            if (!Jobs.ContainsKey(job.Id))
            {
                return Task.FromResult(false);
            }

            Jobs[job.Id] = Clone(job);
            if (step is not null)
            {
                Steps[step.Id] = Clone(step);
            }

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

        public Task<IReadOnlyList<JobStep>> GetStepsAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobStep>>(
                Steps.Values.Where(step => step.JobId == jobId)
                    .OrderBy(step => step.Sequence)
                    .Select(Clone)
                    .ToList());

        public Task<IReadOnlyList<JobStepSummary>> GetStepSummariesAsync(
            IReadOnlyCollection<Guid> jobIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobStepSummary>>(
                Steps.Values.Where(step => jobIds.Contains(step.JobId))
                    .OrderBy(step => step.JobId)
                    .ThenBy(step => step.Sequence)
                    .Select(step => new JobStepSummary(
                        step.Id,
                        step.JobId,
                        step.StepType,
                        step.Sequence,
                        step.Status,
                        step.ToolName,
                        step.ExitCode,
                        step.ErrorSummary,
                        step.LogPath,
                        step.StartedAtUtc,
                        step.FinishedAtUtc))
                    .ToList());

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

        public Task<int> MarkInterruptedAsync(DateTimeOffset timestampUtc, CancellationToken cancellationToken = default)
        {
            var running = Jobs.Values
                .Where(job => job.Status is DownloadJobStatus.Running or DownloadJobStatus.CancelRequested)
                .ToList();
            foreach (var job in running)
            {
                job.Status = DownloadJobStatus.Interrupted;
                job.FinishedAtUtc = timestampUtc;
                job.EtaText = null;
                job.RecoveryChecked = false;
                job.ErrorSummary = "应用在任务完成前退出，任务已标记为中断。";
                if (Items.TryGetValue(job.PlaylistItemId, out var item))
                {
                    item.Status = PlaylistItemStatus.Interrupted;
                    item.DownloadProgressPercent = null;
                    item.EtaText = null;
                }
            }

            foreach (var step in Steps.Values.Where(step => running.Any(job => job.Id == step.JobId) &&
                                                              step.Status is JobStepStatus.Queued or JobStepStatus.Running))
            {
                step.Interrupt(timestampUtc, "应用在任务完成前退出，任务已标记为中断。");
            }

            return Task.FromResult(running.Count);
        }

        public Task SetRecoveryNoteAsync(Guid jobId, string errorSummary, CancellationToken cancellationToken = default)
        {
            if (Jobs.TryGetValue(jobId, out var job))
            {
                job.ErrorSummary = errorSummary;
                job.RecoveryChecked = true;
            }

            return Task.CompletedTask;
        }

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
            ExitCode = source.ExitCode,
            AttemptNumber = source.AttemptNumber,
            RetryOfJobId = source.RetryOfJobId,
            RecoveryChecked = source.RecoveryChecked,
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
                AudioQuality = source.Options.AudioQuality,
                VideoFormatId = source.Options.VideoFormatId,
                AudioFormatId = source.Options.AudioFormatId
            }
        };

        private static JobStep Clone(JobStep source) => new()
        {
            Id = source.Id,
            JobId = source.JobId,
            StepType = source.StepType,
            Sequence = source.Sequence,
            Status = source.Status,
            ToolName = source.ToolName,
            ExitCode = source.ExitCode,
            ErrorSummary = source.ErrorSummary,
            LogPath = source.LogPath,
            StartedAtUtc = source.StartedAtUtc,
            FinishedAtUtc = source.FinishedAtUtc
        };
    }

    private sealed class StubDownloader : IYtDlpDownloader
    {
        private readonly Func<
            YtDlpDownloadRequest,
            Action<YtDlpDownloadProgress>?,
            Action<ProcessOutputLine>?,
            CancellationToken,
            Task<YtDlpDownloadResult>> _handler;
        public int Calls { get; private set; }

        public StubDownloader() : this((_, _, _, _) =>
            throw new InvalidOperationException("No download expected in this test."))
        {
        }

        public StubDownloader(
            Func<
                YtDlpDownloadRequest,
                Action<YtDlpDownloadProgress>?,
                Action<ProcessOutputLine>?,
                CancellationToken,
                Task<YtDlpDownloadResult>> handler)
        {
            _handler = handler;
        }

        public Task<YtDlpDownloadResult> DownloadAsync(
            YtDlpDownloadRequest request,
            Action<YtDlpDownloadProgress>? onProgress = null,
            Action<ProcessOutputLine>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return _handler(request, onProgress, onOutputLine, cancellationToken);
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

        public string GetStepLogPath(Guid jobId, Guid stepId) =>
            $"mem://jobs/{jobId:N}/{stepId:N}.log";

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

        public string GetAt(string logPath) =>
            _logs.TryGetValue(logPath, out var builder) ? builder.ToString() : string.Empty;
    }
}
