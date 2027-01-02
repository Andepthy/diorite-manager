using System.Text;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Subtitles;
using DioriteManager.Application.Transcription;
using DioriteManager.Application.Translation;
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
        var invalid = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            }));
        Assert.False(invalid.IsSuccess);
        Assert.Contains("至少选择", invalid.ErrorMessage);
        Assert.Empty(repository.Jobs);

        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));
        Assert.True(created.IsSuccess);
        Assert.Equal(PlaylistItemStatus.Queued, repository.Items[seeded.ItemId].Status);
        var queuedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(created.JobId, queuedStep.JobId);
        Assert.Equal(JobStepType.Download, queuedStep.StepType);
        Assert.Equal(JobStepStatus.Queued, queuedStep.Status);

        var duplicate = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));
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

        var result = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(new DownloadJobOptions()));

        Assert.False(result.IsSuccess);
        Assert.Contains("格式", result.ErrorMessage);
        Assert.Empty(repository.Jobs);
        var unsafeSelector = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(new DownloadJobOptions { VideoFormatId = "137+best", AudioFormatId = "140" }));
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
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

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
        Assert.Contains("Stage: Download", log);
        Assert.Contains("Exit code: 0", log);
        Assert.Contains("Status: Completed", log);
        Assert.Contains("[stdout] stdout line", log);
        Assert.Contains("[stderr] stderr line", log);

        var completedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(JobStepStatus.Succeeded, completedStep.Status);
        Assert.Equal(0, completedStep.ExitCode);

        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_PersistsSplitVideoAndAudioProgressAndClearsOnCompletion()
    {
        var repository = new InMemoryJobRepository();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubDownloader(async (_, report, _, cancellationToken) =>
        {
            report?.Invoke(new YtDlpDownloadProgress(
                62.5,
                "0:07",
                DownloadStreamKind.Audio,
                VideoPercent: 100,
                AudioPercent: 25));
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return new YtDlpDownloadResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1);
        });
        await using var service = new DownloadJobService(
            repository,
            new StubSettings(),
            handler,
            new MemoryLogWriter());
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(ValidOptions()));
        try
        {
            var observed = await WaitUntilAsync(() =>
                repository.Items[seeded.ItemId].DownloadProgressPercent == 62.5 &&
                repository.Items[seeded.ItemId].VideoProgressPercent == 100 &&
                repository.Items[seeded.ItemId].AudioProgressPercent == 25 &&
                repository.Items[seeded.ItemId].EtaText == "0:07");

            Assert.True(observed, "Expected split video / audio progress to be persisted while running.");
            var runningJob = repository.Jobs[created.JobId];
            Assert.Equal(100, runningJob.VideoProgressPercent);
            Assert.Equal(25, runningJob.AudioProgressPercent);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed));
        Assert.Null(repository.Items[seeded.ItemId].DownloadProgressPercent);
        Assert.Null(repository.Items[seeded.ItemId].VideoProgressPercent);
        Assert.Null(repository.Items[seeded.ItemId].AudioProgressPercent);
        Assert.Null(repository.Jobs[created.JobId].VideoProgressPercent);
        Assert.Null(repository.Jobs[created.JobId].AudioProgressPercent);
    }

    [Fact]
    public async Task InitializeAsync_PublishesCompletionNotificationWhenEnabled()
    {
        var repository = new InMemoryJobRepository();
        var notifier = new RecordingNotifier();
        var handler = new StubDownloader((_, _, _, _) =>
            Task.FromResult(new YtDlpDownloadResult(true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1)));
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            handler,
            new MemoryLogWriter(),
            completionNotifier: notifier);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed));
        Assert.True(await WaitUntilAsync(() => notifier.Items.Count == 1));

        var notice = Assert.Single(notifier.Items);
        Assert.Equal(created.JobId, notice.JobId);
        Assert.Equal("Job video", notice.VideoTitle);
        Assert.Equal("Jobs", notice.PlaylistName);
        Assert.Equal(JobCompletionOutcome.Completed, notice.Outcome);
        Assert.Equal(["下载"], notice.StepLabels);
        Assert.Null(notice.DetailMessage);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_PublishesFailureNotificationWithErrorSummary()
    {
        var repository = new InMemoryJobRepository();
        var notifier = new RecordingNotifier();
        var handler = new StubDownloader((_, _, _, _) =>
            Task.FromResult(new YtDlpDownloadResult(
                false,
                1,
                string.Empty,
                "boom",
                TimeSpan.FromSeconds(1),
                "yt-dlp 下载失败。",
                0)));
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            handler,
            new MemoryLogWriter(),
            completionNotifier: notifier);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

        Assert.True(await WaitUntilAsync(() => notifier.Items.Count == 1));

        var notice = Assert.Single(notifier.Items);
        Assert.Equal(JobCompletionOutcome.Failed, notice.Outcome);
        Assert.Contains("yt-dlp 下载失败", notice.DetailMessage);
        Assert.Equal(["下载"], notice.StepLabels);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_SkipsCompletionNotificationWhenDisabled()
    {
        var repository = new InMemoryJobRepository();
        var notifier = new RecordingNotifier();
        var handler = new StubDownloader((_, _, _, _) =>
            Task.FromResult(new YtDlpDownloadResult(true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1)));
        var service = new DownloadJobService(
            repository,
            new StubSettings { TaskCompletionNotificationEnabled = false },
            handler,
            new MemoryLogWriter(),
            completionNotifier: notifier);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed));
        await Task.Delay(150);
        Assert.Empty(notifier.Items);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_CollapsesCarriageReturnUpdatesToLatestLineInTaskLog()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var handler = new StubDownloader((_, _, output, _) =>
        {
            void Emit(ProcessOutputChannel channel, string text, bool isCarriageReturnUpdate = false) =>
                output?.Invoke(new ProcessOutputLine(channel, text, isCarriageReturnUpdate));

            Emit(ProcessOutputChannel.StandardOutput, "start");
            Emit(ProcessOutputChannel.StandardOutput, "[download]  10.0% of 1.00MiB at 1.00MiB/s ETA 00:10", true);
            Emit(ProcessOutputChannel.StandardOutput, "[download]  50.0% of 1.00MiB at 1.00MiB/s ETA 00:05", true);
            Emit(ProcessOutputChannel.StandardOutput, "[download] 100% of 1.00MiB in 00:01");
            Emit(ProcessOutputChannel.StandardOutput, "stdout after");
            Emit(ProcessOutputChannel.StandardOutput, "stdout pending 25%", true);
            Emit(ProcessOutputChannel.StandardOutput, "stdout pending 80%", true);
            Emit(ProcessOutputChannel.StandardError, "stderr warning");
            Emit(ProcessOutputChannel.StandardOutput, "tail 10%", true);
            Emit(ProcessOutputChannel.StandardOutput, "tail 90%", true);
            return Task.FromResult(new YtDlpDownloadResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1));
        });
        var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(ValidOptions()));

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));

        var log = logs.Get(created.JobId);
        Assert.Contains("[stdout] start", log);
        Assert.Contains("[stdout] [download] 100% of 1.00MiB in 00:01", log);
        Assert.Contains("[stdout] [download]  10.0% of 1.00MiB", log);
        Assert.DoesNotContain("50.0%", log);
        Assert.Equal(2, log.Split("[download]").Length - 1);
        Assert.Contains("[stdout] stdout after", log);
        Assert.Contains("[stdout] stdout pending 80%", log);
        Assert.DoesNotContain("stdout pending 25%", log);
        Assert.Contains("[stderr] stderr warning", log);
        Assert.True(
            log.IndexOf("[stdout] stdout pending 80%", StringComparison.Ordinal) <
            log.IndexOf("[stderr] stderr warning", StringComparison.Ordinal));
        Assert.Contains("[stdout] tail 90%", log);
        Assert.DoesNotContain("tail 10%", log);

        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_WritesProgressToTaskLogWhileDownloadIsStillRunning()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubDownloader(async (_, _, output, _) =>
        {
            output?.Invoke(new ProcessOutputLine(
                ProcessOutputChannel.StandardOutput,
                "[download]  45.5% of 1.00MiB at 1.00MiB/s ETA 00:10",
                IsCarriageReturnUpdate: true));
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return new YtDlpDownloadResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1);
        });
        await using var service = new DownloadJobService(repository, new StubSettings(), handler, logs);
        var seeded = repository.Seed();
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            DownloadWorkflow(ValidOptions()));
        try
        {
            var observed = await WaitUntilAsync(() =>
                logs.Get(created.JobId).Contains("[stdout] [download]  45.5% of 1.00MiB", StringComparison.Ordinal));

            Assert.True(observed, "Expected the latest progress line in the task log before the download finishes.");
            Assert.Equal(DownloadJobStatus.Running, repository.Jobs[created.JobId].Status);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed));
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
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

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
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));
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
        var videoDirectory = Path.Combine(workingDirectory, "video-job");
        Directory.CreateDirectory(videoDirectory);
        await File.WriteAllTextAsync(Path.Combine(videoDirectory, "Job video.mp4"), "candidate output");
        await File.WriteAllTextAsync(Path.Combine(videoDirectory, "Job video.mp4.part"), "partial");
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
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

        var cancelled = await service.CancelJobAsync(created.JobId);

        Assert.True(cancelled.IsSuccess);
        Assert.Equal(DownloadJobStatus.Cancelled, repository.Jobs[created.JobId].Status);
        Assert.Equal(PlaylistItemStatus.Cancelled, repository.Items[seeded.ItemId].Status);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(JobStepStatus.Cancelled, Assert.Single(repository.Steps.Values).Status);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task DeleteJobAsync_RejectsActiveJobsAndDeletesFinishedJobWithItsLogsAndSteps()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            new StubDownloader(),
            logs);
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
        Assert.True(await repository.AddAsync(job, [step]));
        await logs.AppendAsync(logs.GetLogPath(job.Id), "task log");
        var otherJobId = Guid.NewGuid();
        await logs.AppendAsync(logs.GetLogPath(otherJobId), "other job log");

        repository.Jobs[job.Id].Status = DownloadJobStatus.Running;
        var active = await service.DeleteJobAsync(job.Id);
        Assert.False(active.IsSuccess);
        Assert.Contains("已经结束", active.ErrorMessage);
        Assert.True(repository.Jobs.ContainsKey(job.Id));
        Assert.True(logs.Exists(logs.GetLogPath(job.Id)));

        repository.Jobs[job.Id].Status = DownloadJobStatus.Failed;
        var deleted = await service.DeleteJobAsync(job.Id);
        Assert.True(deleted.IsSuccess);
        Assert.Equal(2, deleted.AttemptNumber);
        Assert.Empty(repository.Jobs);
        Assert.Empty(repository.Steps);
        Assert.False(logs.Exists(logs.GetLogPath(job.Id)));
        Assert.True(logs.Exists(logs.GetLogPath(otherJobId)));

        var missing = await service.DeleteJobAsync(job.Id);
        Assert.False(missing.IsSuccess);
        Assert.Contains("未找到", missing.ErrorMessage);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task DeleteJobAsync_WhenLogDeletionFails_KeepsHistoryAndDoesNotDeleteSteps()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter { FailLogDeletion = true };
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            new StubDownloader(),
            logs);
        var seeded = repository.Seed();
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemId,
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
        Assert.True(await repository.AddAsync(job, [step]));
        repository.Jobs[job.Id].Status = DownloadJobStatus.Completed;
        await logs.AppendAsync(logs.GetLogPath(job.Id), "task log");

        var result = await service.DeleteJobAsync(job.Id);

        Assert.False(result.IsSuccess);
        Assert.Contains("无法删除日志文件", result.ErrorMessage);
        Assert.Contains("任务记录已保留", result.ErrorMessage);
        Assert.True(repository.Jobs.ContainsKey(job.Id));
        Assert.Single(repository.Steps.Values);
        Assert.True(logs.Exists(logs.GetLogPath(job.Id)));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task DeleteJobAsync_WhenRecordDeletionFailsAfterLogs_ReportsItAndCanBeRetried()
    {
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var service = new DownloadJobService(
            repository,
            new StubSettings(),
            new StubDownloader(),
            logs);
        var seeded = repository.Seed();
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemId,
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
        Assert.True(await repository.AddAsync(job, [step]));
        repository.Jobs[job.Id].Status = DownloadJobStatus.Completed;
        await logs.AppendAsync(logs.GetLogPath(job.Id), "task log");

        repository.ThrowOnDelete = true;
        var failed = await service.DeleteJobAsync(job.Id);

        Assert.False(failed.IsSuccess);
        Assert.Contains("日志文件已删除", failed.ErrorMessage);
        Assert.Contains("模拟的数据库错误", failed.ErrorMessage);
        Assert.True(repository.Jobs.ContainsKey(job.Id));
        Assert.Single(repository.Steps.Values);
        Assert.False(logs.Exists(logs.GetLogPath(job.Id)));

        repository.ThrowOnDelete = false;
        var retried = await service.DeleteJobAsync(job.Id);
        Assert.True(retried.IsSuccess);
        Assert.Empty(repository.Jobs);
        Assert.Empty(repository.Steps);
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
        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, DownloadWorkflow(ValidOptions()));

        var completed = await WaitUntilAsync(() =>
            repository.Jobs[created.JobId].Status == DownloadJobStatus.Completed);

        Assert.True(completed);
        var log = logs.Get(created.JobId);
        Assert.Contains("output truncated", log);
        Assert.DoesNotContain("after-limit", log);
        Assert.True(log.Length < DownloadJobService.MaxStreamedOutputCharacters + 2_000);
        await service.DisposeAsync();
    }

    [Fact]
    public async Task InitializeAsync_RunsTranscriptionWithWorkflowOptionsAndPublishesCodeBasedSrt()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var transcriber = new StubTranscriber((request, output, _) =>
        {
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, "[transcribe] 25%"));
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,500\nHello world\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(2), null, null, outputPath));
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            logs,
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly(new TranscriptionJobOptions(VadFilter: false, UseBatched: false)));
        var queuedStep = Assert.Single(repository.Steps.Values);
        Assert.Equal(JobStepType.Transcribe, queuedStep.StepType);
        Assert.Equal("faster-whisper-xxl", queuedStep.ToolName);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));

        var request = Assert.Single(transcriber.Requests);
        Assert.Equal(workspace.VideoPath, request.VideoPath);
        Assert.Equal(workspace.ExecutablePath, request.ConfiguredExecutablePath);
        Assert.False(request.VadFilter);
        Assert.False(request.UseBatched);
        Assert.Equal(workspace.TargetSubtitlePath, repository.Jobs[created.JobId].TranscriptionOutputPath);
        Assert.Contains("Hello world", await File.ReadAllTextAsync(workspace.TargetSubtitlePath));
        var completedStep = Assert.Single(await repository.GetStepsAsync(created.JobId));
        Assert.Equal(JobStepStatus.Succeeded, completedStep.Status);
        Assert.Equal(0, completedStep.ExitCode);
        Assert.Contains("Stage: Transcribe", logs.Get(created.JobId));
        Assert.Contains("[stdout] [transcribe] 25%", logs.Get(created.JobId));
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        Assert.False(Directory.Exists(Path.Combine(
            Path.GetTempPath(), "DioriteManager", "transcription", created.JobId.ToString("N"))));
    }

    [Fact]
    public async Task InitializeAsync_ReportsTranscriptionProgressAndEta()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var transcriber = new StubTranscriber(async (request, output, cancellationToken) =>
        {
            output?.Invoke(new ProcessOutputLine(
                ProcessOutputChannel.StandardOutput,
                " 45% | 2046/4564 | 01:52<<02:18 | 18.13 audio seconds/s"));
            await Task.Delay(400, cancellationToken);
            output?.Invoke(new ProcessOutputLine(
                ProcessOutputChannel.StandardOutput,
                " 78% | 3554/4564 | 01:23<<00:23 | 42.41 audio seconds/s"));
            await Task.Delay(300, cancellationToken);
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,500\nHello world\n");
            return new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(2), null, null, outputPath);
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly(new TranscriptionJobOptions()));

        var sawFirstProgress = await WaitUntilAsync(() =>
            repository.Items[seeded.ItemId].DownloadProgressPercent == 45 &&
            repository.Items[seeded.ItemId].EtaText == "02:18");
        var sawSecondProgress = await WaitUntilAsync(() =>
            repository.Items[seeded.ItemId].DownloadProgressPercent == 78 &&
            repository.Items[seeded.ItemId].EtaText == "00:23");
        var completed = await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed);

        Assert.True(sawFirstProgress, "Expected transcribed progress 45% with ETA 02:18 while running.");
        Assert.True(sawSecondProgress, "Expected transcribed progress 78% with ETA 00:23 while running.");
        Assert.True(completed);
        Assert.Null(repository.Items[seeded.ItemId].DownloadProgressPercent);
        Assert.Null(repository.Items[seeded.ItemId].EtaText);
    }

    [Fact]
    public async Task InitializeAsync_RepairsZeroDurationCueBeforePublishingSrt()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var transcriber = new StubTranscriber((request, _, _) =>
        {
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(
                outputPath,
                "1\n00:00:00,000 --> 00:00:01,000\nOne\n\n" +
                "2\n00:00:02,000 --> 00:00:02,000\nZero\n\n" +
                "3\n00:00:03,000 --> 00:00:04,000\nThree\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, null, outputPath));
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        var logs = new MemoryLogWriter();
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            logs,
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly(new TranscriptionJobOptions()));

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));
        var saved = SrtParser.Parse(await File.ReadAllTextAsync(workspace.TargetSubtitlePath));
        var zero = saved.Cues[1];
        Assert.Equal(TimeSpan.FromMilliseconds(1900), zero.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(2100), zero.End);
        Assert.Equal("Zero", zero.Text);
        var step = Assert.Single(await repository.GetStepsAsync(created.JobId));
        Assert.Equal(JobStepStatus.Succeeded, step.Status);
        var log = logs.Get(created.JobId);
        Assert.Contains("Subtitle timeline normalization:", log);
        Assert.Contains("Cue 2: 00:00:02,000 --> 00:00:02,000 => 00:00:01,900 --> 00:00:02,100", log);
    }

    [Fact]
    public async Task InitializeAsync_KeepsKnownWhisperCrashAsSuccessfulStepWithWarning()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var transcriber = new StubTranscriber((request, _, _) =>
        {
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,000\nStill valid\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true,
                unchecked((int)0xC0000409),
                string.Empty,
                string.Empty,
                TimeSpan.FromSeconds(1),
                null,
                "known crash on exit",
                outputPath));
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            logs,
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly());

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));
        var step = Assert.Single(await repository.GetStepsAsync(created.JobId));
        Assert.Equal(JobStepStatus.SucceededWithWarning, step.Status);
        Assert.Equal(unchecked((int)0xC0000409), step.ExitCode);
        Assert.Contains("known crash", step.ErrorSummary);
        Assert.Equal(unchecked((int)0xC0000409), repository.Jobs[created.JobId].ExitCode);
        Assert.True(File.Exists(workspace.TargetSubtitlePath));
    }

    [Fact]
    public async Task InitializeAsync_SkipsTranscriptionWhenTargetSubtitleAlreadyExists()
    {
        using var workspace = new TranscriptionWorkspace();
        Directory.CreateDirectory(workspace.SubtitleDirectory);
        await File.WriteAllTextAsync(workspace.TargetSubtitlePath, "existing subtitle");
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var transcriber = new StubTranscriber((_, _, _) =>
            throw new InvalidOperationException("The tool must not run when the subtitle already exists."));
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            logs,
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly());

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));
        Assert.Empty(transcriber.Requests);
        Assert.Equal("existing subtitle", await File.ReadAllTextAsync(workspace.TargetSubtitlePath));
        Assert.Contains("Transcript skipped", logs.Get(created.JobId));
        Assert.Equal(JobStepStatus.Succeeded, Assert.Single(await repository.GetStepsAsync(created.JobId)).Status);
        Assert.Equal(workspace.TargetSubtitlePath, repository.Jobs[created.JobId].TranscriptionOutputPath);
    }

    [Fact]
    public async Task InitializeAsync_FailsTranscriptionWhenNoLocalVideoOrAudioExists()
    {
        using var workspace = new TranscriptionWorkspace(createVideo: false);
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var transcriber = new StubTranscriber((_, _, _) =>
            throw new InvalidOperationException("The tool must not run without a source media file."));
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            logs,
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly());

        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Failed));
        var job = repository.Jobs[created.JobId];
        Assert.Contains("未找到可转录的本地媒体文件", job.ErrorSummary);
        Assert.Equal(JobStepStatus.Failed, Assert.Single(await repository.GetStepsAsync(created.JobId)).Status);
        Assert.Empty(transcriber.Requests);
    }

    [Fact]
    public async Task RetryJobAsync_TranscriptionCreatesNewAttemptWithTranscribeStep()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var calls = 0;
        var transcriber = new StubTranscriber((request, _, _) =>
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromResult(new FasterWhisperTranscriptionResult(
                    false, 1, string.Empty, "temporary failure", TimeSpan.Zero, "temporary failure", null, null));
            }

            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,000\nRetried\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, null, outputPath));
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader(),
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            TranscriptionOnly(new TranscriptionJobOptions(VadFilter: false, UseBatched: true)));
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Failed));

        var retried = await service.RetryJobAsync(created.JobId);

        Assert.True(retried.IsSuccess);
        Assert.Equal(2, retried.AttemptNumber);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(retried.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));
        var retry = repository.Jobs[retried.JobId];
        Assert.Equal(created.JobId, retry.RetryOfJobId);
        Assert.False(retry.TranscriptionVadFilter);
        Assert.True(retry.TranscriptionUseBatched);
        Assert.Equal(2, calls);
        Assert.Equal(JobStepType.Transcribe, Assert.Single(await repository.GetStepsAsync(retried.JobId)).StepType);
    }

    [Fact]
    public async Task CreateTaskAsync_RequiresAtLeastOneStageAndValidatesTranscriptAndTranslation()
    {
        var repository = new InMemoryJobRepository();
        await using var service = new DownloadJobService(
            repository,
            new StubSettings(),
            new StubDownloader(),
            new MemoryLogWriter());
        var seeded = repository.Seed();
        var noStages = new TaskWorkflowOptions(
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            },
            Transcribe: false,
            TranscriptionJobOptions.Default);

        var empty = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, noStages);
        Assert.False(empty.IsSuccess);
        Assert.Contains("至少选择一个", empty.ErrorMessage);

        var translation = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            noStages with { Translation = new TranslationJobOptions(Guid.NewGuid()) });
        Assert.False(translation.IsSuccess);
        Assert.Contains("未启用", translation.ErrorMessage);

        var unsupportedModel = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            noStages with
            {
                Transcribe = true,
                Transcription = TranscriptionJobOptions.Default with { Model = "not-a-model" }
            });
        Assert.False(unsupportedModel.IsSuccess);
        Assert.Contains("受支持的转录模型", unsupportedModel.ErrorMessage);

        var invalidLanguage = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            noStages with
            {
                Transcribe = true,
                Transcription = TranscriptionJobOptions.Default with
                {
                    Language = new string('x', TranscriptionJobOptions.MaxLanguageLength + 1)
                }
            });
        Assert.False(invalidLanguage.IsSuccess);
        Assert.Contains("转录语言无效", invalidLanguage.ErrorMessage);
        Assert.Empty(repository.Jobs);
        Assert.Empty(repository.Steps);
    }

    [Fact]
    public async Task InitializeAsync_RunsDownloadThenTranscriptionAsOneTaskWithBothStepLogs()
    {
        using var workspace = new TranscriptionWorkspace(createVideo: false);
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var order = new List<string>();
        var downloader = new StubDownloader((request, progress, _, _) =>
        {
            order.Add("download");
            File.WriteAllText(workspace.VideoPath, "downloaded media fixture");
            progress?.Invoke(new YtDlpDownloadProgress(100, null));
            return Task.FromResult(new YtDlpDownloadResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(1), null, 1));
        });
        var transcriber = new StubTranscriber((request, output, _) =>
        {
            order.Add("transcribe");
            output?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, "[transcribe] 25%"));
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,500\nHello workflow\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.FromSeconds(2), null, null, outputPath));
        });
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            downloader,
            logs,
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(
                ValidOptions(),
                Transcribe: true,
                new TranscriptionJobOptions(
                    VadFilter: false,
                    UseBatched: false,
                    Model: "small.en",
                    Language: "Chinese")));

        Assert.True(created.IsSuccess, created.ErrorMessage);
        var queuedJob = Assert.Single(repository.Jobs.Values);
        var queuedSteps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal([JobStepType.Download, JobStepType.Transcribe], queuedSteps.Select(step => step.StepType));
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));

        Assert.Equal(["download", "transcribe"], order);
        var completed = repository.Jobs[created.JobId];
        Assert.Equal("small.en", completed.TranscriptionModel);
        Assert.Equal("Chinese", completed.TranscriptionLanguage);
        Assert.Equal(workspace.TargetSubtitlePath, completed.TranscriptionOutputPath);
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        var completedSteps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal(2, completedSteps.Count);
        Assert.All(completedSteps, step => Assert.Equal(JobStepStatus.Succeeded, step.Status));
        Assert.Equal("yt-dlp", completedSteps[0].ToolName);
        Assert.Equal("faster-whisper-xxl", completedSteps[1].ToolName);
        var transcriptionRequest = Assert.Single(transcriber.Requests);
        Assert.Equal("small.en", transcriptionRequest.Model);
        Assert.Equal("Chinese", transcriptionRequest.Language);
        var taskLog = logs.Get(created.JobId);
        Assert.Contains("Stage completed: Download", taskLog);
        Assert.Contains("Next step: Transcribe", taskLog);
        Assert.Contains("model=small.en", taskLog);
        Assert.Contains("language=Chinese", taskLog);
        Assert.Contains("Tool: yt-dlp", taskLog);
        Assert.Contains("Tool: faster-whisper-xxl", taskLog);
        Assert.Contains("[stdout] [transcribe] 25%", taskLog);
        Assert.Equal(
            "1\n00:00:00,000 --> 00:00:01,500\nHello workflow\n",
            await File.ReadAllTextAsync(workspace.TargetSubtitlePath));
        Assert.Single(repository.Jobs);
    }

    [Fact]
    public async Task InitializeAsync_WhenDownloadFails_SkipsTranscriptionAndMarksItNotExecuted()
    {
        using var workspace = new TranscriptionWorkspace(createVideo: false);
        var repository = new InMemoryJobRepository();
        var transcriber = new StubTranscriber((_, _, _) =>
            throw new InvalidOperationException("Transcription must not run after a download failure."));
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            new StubDownloader((_, _, _, _) => Task.FromResult(new YtDlpDownloadResult(
                false, 1, string.Empty, "network error", TimeSpan.Zero, "下载失败", 0))),
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(ValidOptions(), Transcribe: true, TranscriptionJobOptions.Default));
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Failed));

        var steps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal([JobStepStatus.Failed, JobStepStatus.Skipped], steps.Select(step => step.Status));
        Assert.Contains("前序下载步骤未成功", steps[1].ErrorSummary);
        Assert.Null(steps[1].StartedAtUtc);
        Assert.Empty(transcriber.Requests);
        Assert.Equal(PlaylistItemStatus.Failed, repository.Items[seeded.ItemId].Status);
    }

    [Fact]
    public async Task InitializeAsync_WhenTranscriptionFails_KeepsSuccessfulDownloadStepInSameTask()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        var downloader = new StubDownloader((_, _, _, _) => Task.FromResult(new YtDlpDownloadResult(
            true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, 1)));
        var transcriber = new StubTranscriber((_, _, _) => Task.FromResult(
            new FasterWhisperTranscriptionResult(
                false, 1, string.Empty, "gpu error", TimeSpan.Zero, "转录失败", null, null)));
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            downloader,
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(ValidOptions(), Transcribe: true, TranscriptionJobOptions.Default));
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Failed));

        Assert.Single(repository.Jobs);
        var steps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal([JobStepStatus.Succeeded, JobStepStatus.Failed], steps.Select(step => step.Status));
        Assert.Equal(PlaylistItemStatus.Failed, repository.Items[seeded.ItemId].Status);
        Assert.Contains("转录失败", repository.Jobs[created.JobId].ErrorSummary);
    }

    [Fact]
    public async Task RetryJobAsync_WorkflowRestartsSelectedStagesInANewAttempt()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        var downloadCalls = 0;
        var transcriptionCalls = 0;
        var downloader = new StubDownloader((_, _, _, _) =>
        {
            Interlocked.Increment(ref downloadCalls);
            return Task.FromResult(new YtDlpDownloadResult(
                true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, 1));
        });
        var transcriber = new StubTranscriber((request, _, _) =>
        {
            if (Interlocked.Increment(ref transcriptionCalls) == 1)
            {
                return Task.FromResult(new FasterWhisperTranscriptionResult(
                    false, 1, string.Empty, "temporary failure", TimeSpan.Zero, "temporary failure", null, null));
            }

            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,000\nRetried workflow\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, null, outputPath));
        });
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            downloader,
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(
                ValidOptions(),
                Transcribe: true,
                new TranscriptionJobOptions(VadFilter: false, UseBatched: true, Model: "distil-large-v3", Language: "ja")));
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Failed));

        var retried = await service.RetryJobAsync(created.JobId);

        Assert.True(retried.IsSuccess, retried.ErrorMessage);
        Assert.Equal(2, retried.AttemptNumber);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(retried.JobId, out var job) &&
            job.Status == DownloadJobStatus.Completed));
        var retry = repository.Jobs[retried.JobId];
        Assert.Equal(created.JobId, retry.RetryOfJobId);
        Assert.False(retry.TranscriptionVadFilter);
        Assert.True(retry.TranscriptionUseBatched);
        Assert.Equal("distil-large-v3", retry.TranscriptionModel);
        Assert.Equal("ja", retry.TranscriptionLanguage);
        var retrySteps = await repository.GetStepsAsync(retried.JobId);
        Assert.Equal([JobStepType.Download, JobStepType.Transcribe], retrySteps.Select(step => step.StepType));
        Assert.All(retrySteps, step => Assert.Equal(JobStepStatus.Succeeded, step.Status));
        Assert.Equal(2, downloadCalls);
        Assert.Equal(2, transcriptionCalls);
        Assert.Equal(2, repository.Jobs.Count);
    }

    [Fact]
    public async Task CancelJobAsync_DuringDownloadCancelsTaskAndSkipsTranscriptionStage()
    {
        using var workspace = new TranscriptionWorkspace();
        var repository = new InMemoryJobRepository();
        var transcriber = new StubTranscriber((_, _, _) =>
            throw new InvalidOperationException("Transcription must not start after cancellation."));
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        var downloader = new StubDownloader(async (_, _, _, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new YtDlpDownloadResult(true, 0, string.Empty, string.Empty, TimeSpan.Zero, null, 1);
        });
        await using var service = new DownloadJobService(
            repository,
            new StubSettings { FasterWhisperPath = workspace.ExecutablePath },
            downloader,
            new MemoryLogWriter(),
            transcriber);
        await service.InitializeAsync();
        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(ValidOptions(), Transcribe: true, TranscriptionJobOptions.Default));
        Assert.True(await WaitUntilAsync(() =>
            repository.Steps.Values.Any(step =>
                step.JobId == created.JobId &&
                step.StepType == JobStepType.Download &&
                step.Status == JobStepStatus.Running)));

        var cancelled = await service.CancelJobAsync(created.JobId);

        Assert.True(cancelled.IsSuccess, cancelled.ErrorMessage);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var job) &&
            job.Status == DownloadJobStatus.Cancelled));
        var steps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal([JobStepStatus.Cancelled, JobStepStatus.Skipped], steps.Select(step => step.Status));
        Assert.Contains("任务已取消", steps[1].ErrorSummary);
        Assert.Null(steps[1].StartedAtUtc);
        Assert.Empty(transcriber.Requests);
        Assert.Equal(PlaylistItemStatus.Cancelled, repository.Items[seeded.ItemId].Status);
    }

    [Fact]
    public async Task InitializeAsync_RunsTranslationOnlyTaskWithProfileSnapshotAndWarning()
    {
        using var workspace = new TranslationJobWorkspace();
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var profile = new LlmTranslationProfile
        {
            Id = Guid.NewGuid(),
            Name = "Test translation",
            ApiBase = "https://api.example.test/v1",
            Model = "test-model",
            ApiKey = "secret-key"
        };
        var settings = new StubSettings
        {
            VideoCaptionerPath = workspace.ExecutablePath,
            LlmBatchSize = 30,
            LlmThreadCount = 7,
            LlmProfiles = [profile],
            TextReplacementRules =
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("他妈的", string.Empty)
            ]
        };
        var warning = "1 条字幕在批次返工 1 次后仍无译文，已回退为英文原文。";
        var translator = new StubTranslationService(request =>
        {
            var stagedPath = Path.Combine(request.StagingDirectory, "translated-zh.srt");
            File.WriteAllText(
                stagedPath,
                "1\n00:00:00,000 --> 00:00:01,000\n你好\n\n2\n00:00:02,000 --> 00:00:03,000\n世界\n",
                Encoding.UTF8);
            return Task.FromResult(new SubtitleTranslationResult(
                true,
                stagedPath,
                null,
                warning,
                1,
                1,
                0,
                0,
                TimeSpan.FromSeconds(3),
                new SubtitleProcessingDiagnostics(
                    [
                        new SubtitleTimecodeMismatch(
                            2,
                            TimeSpan.FromSeconds(2),
                            TimeSpan.FromSeconds(3),
                            2100,
                            3100)
                    ],
                    [
                        new CharacterConversion("軟", "软", 1),
                        new CharacterConversion("體", "体", 2)
                    ],
                    TraditionalConversionChecked: true)));
        });
        var seeded = repository.Seed(
            workspace.WorkingDirectory,
            workspace.SubtitleDirectory,
            translationPrompt: "Keep the glossary.");
        var originalEnglish = await File.ReadAllTextAsync(workspace.EnglishSubtitlePath);
        await using var service = new DownloadJobService(
            repository,
            settings,
            new StubDownloader(),
            logs,
            translationService: translator);
        await service.InitializeAsync();
        var workflow = new TaskWorkflowOptions(
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            },
            Transcribe: false,
            TranscriptionJobOptions.Default,
            new TranslationJobOptions(profile.Id, TranslationPostProcessingOptions.Default));

        var created = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, workflow);

        Assert.True(created.IsSuccess, created.ErrorMessage);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var completedJob) &&
            completedJob.Status == DownloadJobStatus.Completed));
        var job = repository.Jobs[created.JobId];
        Assert.Equal(profile.Id, job.TranslationProfileId);
        Assert.Equal(profile.Name, job.TranslationProfileName);
        Assert.Equal(profile.ApiBase, job.TranslationApiBase);
        Assert.Equal(profile.Model, job.TranslationModel);
        Assert.Equal(settings.LlmBatchSize, job.TranslationBatchSize);
        Assert.Equal(settings.LlmThreadCount, job.TranslationThreadCount);
        Assert.Equal("zh-Hans", job.TranslationTargetLanguage);
        Assert.Equal("Keep the glossary.", job.TranslationPrompt);
        Assert.True(job.TranslationCustomReplacementsEnabled);
        Assert.True(job.TranslationSanitizeEnabled);
        Assert.True(job.TranslationTraditionalToSimplifiedEnabled);
        Assert.Equal(
            [new TextReplacementRule("奥利弗", "Oliver"), new TextReplacementRule("他妈的", string.Empty)],
            TextReplacementSnapshot.Deserialize(job.TranslationCustomReplacements));
        Assert.Equal(workspace.ChineseSubtitlePath, job.TranslationOutputPath);
        Assert.Equal(originalEnglish, await File.ReadAllTextAsync(workspace.EnglishSubtitlePath));
        Assert.True(File.Exists(workspace.ChineseSubtitlePath));
        Assert.Contains("你好", await File.ReadAllTextAsync(workspace.ChineseSubtitlePath));
        var step = Assert.Single(await repository.GetStepsAsync(created.JobId));
        Assert.Equal(JobStepType.Translate, step.StepType);
        Assert.Equal(JobStepStatus.SucceededWithWarning, step.Status);
        Assert.Equal("VideoCaptioner", step.ToolName);
        Assert.Contains("回退为英文原文", step.ErrorSummary);
        Assert.Equal(PlaylistItemStatus.Completed, repository.Items[seeded.ItemId].Status);
        var request = Assert.Single(translator.Requests);
        Assert.Equal("secret-key", request.ApiKey);
        Assert.Equal(profile.ApiBase, request.ApiBase);
        Assert.Equal(profile.Model, request.Model);
        Assert.Equal(settings.LlmBatchSize, request.BatchSize);
        Assert.Equal(settings.LlmThreadCount, request.ThreadCount);
        Assert.Equal("Keep the glossary.", request.Prompt);
        Assert.Equal(workspace.EnglishSubtitlePath, request.SourceSrtPath);
        Assert.Equal(workspace.ExecutablePath, request.ConfiguredExecutablePath);
        Assert.Equal(TranslationPostProcessingOptions.Default, request.PostProcessing);
        Assert.Equal(
            [new TextReplacementRule("奥利弗", "Oliver"), new TextReplacementRule("他妈的", string.Empty)],
            request.CustomReplacements);
        var log = logs.Get(created.JobId);
        Assert.Contains("Tool: VideoCaptioner", log);
        Assert.Contains("postProcess(custom=True, sanitize=True, traditionalToSimplified=True)", log);
        Assert.Contains("Stage: Translate", log);
        Assert.Contains("Retried batches: 1", log);
        Assert.Contains("Fallback cues: 1", log);
        Assert.Contains("Warning: 1 条字幕", log);
        Assert.Contains("Subtitle timecodes (source timecodes kept):", log);
        Assert.Contains("Cue 2: source 00:00:02,000 --> 00:00:03,000 (model returned 00:00:02,100 --> 00:00:03,100)", log);
        Assert.Contains("Traditional characters: 軟→软 ×1, 體→体 ×2", log);
        Assert.DoesNotContain("Oliver", log);
        Assert.Contains("Status: Completed", log);
        Assert.DoesNotContain("secret-key", log);
    }

    [Fact]
    public async Task CreateTaskAsync_TranslationRequiresAbsentTargetSourceAndSettingsApiKey()
    {
        using var workspace = new TranslationJobWorkspace();
        var repository = new InMemoryJobRepository();
        var profile = new LlmTranslationProfile
        {
            Id = Guid.NewGuid(),
            Name = "Test translation",
            ApiBase = "https://api.example.test/v1",
            Model = "test-model",
            ApiKey = "secret-key"
        };
        var settings = new StubSettings
        {
            VideoCaptionerPath = workspace.ExecutablePath,
            LlmProfiles = [profile]
        };
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            settings,
            new StubDownloader(),
            new MemoryLogWriter(),
            translationService: new StubTranslationService(_ => Task.FromResult(
                new SubtitleTranslationResult(false, null, "not called", null, 0, 0, 0, null, TimeSpan.Zero))));
        var workflow = new TaskWorkflowOptions(
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            },
            Transcribe: false,
            TranscriptionJobOptions.Default,
            new TranslationJobOptions(profile.Id));

        await File.WriteAllTextAsync(workspace.ChineseSubtitlePath, "existing");
        var existingTarget = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, workflow);
        Assert.False(existingTarget.IsSuccess);
        Assert.Contains("已存在中文字幕", existingTarget.ErrorMessage);

        File.Delete(workspace.ChineseSubtitlePath);
        File.Delete(workspace.EnglishSubtitlePath);
        var missingSource = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, workflow);
        Assert.False(missingSource.IsSuccess);
        Assert.Contains("未找到可翻译的英文字幕", missingSource.ErrorMessage);

        await File.WriteAllTextAsync(workspace.EnglishSubtitlePath, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");
        settings.LlmProfiles = [profile with { ApiKey = string.Empty }];
        var missingKey = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, workflow);
        Assert.False(missingKey.IsSuccess);
        Assert.Contains("API Key", missingKey.ErrorMessage);
        Assert.Empty(repository.Jobs);
    }

    [Fact]
    public async Task InitializeAsync_RunsDownloadTranscribeAndTranslateAsOneTask()
    {
        using var workspace = new TranslationJobWorkspace(createVideo: true);
        var repository = new InMemoryJobRepository();
        var logs = new MemoryLogWriter();
        var order = new List<string>();
        var downloader = new StubDownloader((request, progress, _, _) =>
        {
            order.Add("download");
            progress?.Invoke(new YtDlpDownloadProgress(100, null));
            Directory.CreateDirectory(Path.GetDirectoryName(workspace.VideoPath)!);
            File.WriteAllText(workspace.VideoPath, "downloaded media fixture");
            return Task.FromResult(new YtDlpDownloadResult(
                true,
                0,
                string.Empty,
                string.Empty,
                TimeSpan.FromSeconds(1),
                null,
                1));
        });
        var transcriber = new StubTranscriber((request, _, _) =>
        {
            order.Add("transcribe");
            var outputPath = Path.Combine(
                request.OutputDirectory,
                Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
            File.WriteAllText(outputPath, "1\n00:00:00,000 --> 00:00:01,000\nHello workflow\n");
            return Task.FromResult(new FasterWhisperTranscriptionResult(
                true,
                0,
                string.Empty,
                string.Empty,
                TimeSpan.FromSeconds(2),
                null,
                null,
                outputPath));
        });
        var profile = new LlmTranslationProfile
        {
            Id = Guid.NewGuid(),
            Name = "Pipeline translation",
            ApiBase = "https://api.example.test/v1",
            Model = "test-model",
            ApiKey = "secret-key"
        };
        var translator = new StubTranslationService(request =>
        {
            order.Add("translate");
            var stagedPath = Path.Combine(request.StagingDirectory, "translated-zh.srt");
            File.WriteAllText(stagedPath, "1\n00:00:00,000 --> 00:00:01,000\n你好，流程！\n");
            return Task.FromResult(new SubtitleTranslationResult(
                true,
                stagedPath,
                null,
                null,
                0,
                0,
                0,
                0,
                TimeSpan.FromSeconds(3)));
        });
        var settings = new StubSettings
        {
            FasterWhisperPath = workspace.FasterWhisperPath,
            VideoCaptionerPath = workspace.ExecutablePath,
            LlmProfiles = [profile]
        };
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            settings,
            downloader,
            logs,
            transcriber,
            translationService: translator);
        await service.InitializeAsync();

        var created = await service.CreateTaskAsync(
            seeded.PlaylistId,
            seeded.ItemId,
            new TaskWorkflowOptions(
                ValidOptions(),
                Transcribe: true,
                TranscriptionJobOptions.Default,
                new TranslationJobOptions(profile.Id)));

        Assert.True(created.IsSuccess, created.ErrorMessage);
        Assert.True(await WaitUntilAsync(() =>
            repository.Jobs.TryGetValue(created.JobId, out var completedJob) &&
            completedJob.Status == DownloadJobStatus.Completed));
        Assert.Equal(["download", "transcribe", "translate"], order);
        var steps = await repository.GetStepsAsync(created.JobId);
        Assert.Equal(
            [JobStepType.Download, JobStepType.Transcribe, JobStepType.Translate],
            steps.Select(step => step.StepType));
        Assert.All(steps, step => Assert.Equal(JobStepStatus.Succeeded, step.Status));
        var job = repository.Jobs[created.JobId];
        Assert.Equal(workspace.EnglishSubtitlePath, job.TranscriptionOutputPath);
        Assert.Equal(workspace.ChineseSubtitlePath, job.TranslationOutputPath);
        Assert.True(File.Exists(workspace.ChineseSubtitlePath));
        var log = logs.Get(created.JobId);
        Assert.Contains("Stage completed: Download", log);
        Assert.Contains("Next step: Transcribe", log);
        Assert.Contains("Stage completed: Transcribe", log);
        Assert.Contains("Next step: Translate", log);
        Assert.Contains("Stage: Translate", log);
    }

    [Fact]
    public async Task CreateTaskAsync_TranslationRejectsInvalidCustomReplacementRules()
    {
        using var workspace = new TranslationJobWorkspace();
        var repository = new InMemoryJobRepository();
        var profile = new LlmTranslationProfile
        {
            Id = Guid.NewGuid(),
            Name = "Invalid rules profile",
            ApiBase = "https://api.example.test/v1",
            Model = "test-model",
            ApiKey = "secret-key"
        };
        var settings = new StubSettings
        {
            VideoCaptionerPath = workspace.ExecutablePath,
            LlmProfiles = [profile],
            TextReplacementRules =
            [
                new TextReplacementRule("same", "a"),
                new TextReplacementRule("same", "b")
            ]
        };
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        await using var service = new DownloadJobService(
            repository,
            settings,
            new StubDownloader(),
            new MemoryLogWriter(),
            translationService: new StubTranslationService(_ => Task.FromResult(
                new SubtitleTranslationResult(false, null, "not called", null, 0, 0, 0, null, TimeSpan.Zero))));
        var workflow = new TaskWorkflowOptions(
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            },
            Transcribe: false,
            TranscriptionJobOptions.Default,
            new TranslationJobOptions(profile.Id, TranslationPostProcessingOptions.Default));

        var result = await service.CreateTaskAsync(seeded.PlaylistId, seeded.ItemId, workflow);

        Assert.False(result.IsSuccess);
        Assert.Contains("翻译设置无效", result.ErrorMessage);
        Assert.Contains("重复", result.ErrorMessage);
        Assert.Empty(repository.Jobs);
    }

    [Fact]
    public async Task RetryJobAsync_TranslationClonesSnapshotAndRequeuesTranslate()
    {
        using var workspace = new TranslationJobWorkspace();
        var repository = new InMemoryJobRepository();
        var seeded = repository.Seed(workspace.WorkingDirectory, workspace.SubtitleDirectory);
        var profile = new LlmTranslationProfile
        {
            Id = Guid.NewGuid(),
            Name = "Snapshot profile",
            ApiBase = "https://api.example.test/v1",
            Model = "snapshot-model",
            ApiKey = "secret-key"
        };
        var originalId = Guid.NewGuid();
        repository.Jobs[originalId] = new DownloadJob
        {
            Id = originalId,
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemId,
            VideoId = repository.Items[seeded.ItemId].VideoId,
            Status = DownloadJobStatus.Failed,
            ErrorSummary = "failed",
            AttemptNumber = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            TranslationProfileId = profile.Id,
            TranslationProfileName = profile.Name,
            TranslationApiBase = profile.ApiBase,
            TranslationModel = profile.Model,
            TranslationBatchSize = 30,
            TranslationThreadCount = 7,
            TranslationTargetLanguage = "zh-Hans",
            TranslationPrompt = "snapshot prompt",
            TranslationCustomReplacementsEnabled = true,
            TranslationSanitizeEnabled = false,
            TranslationTraditionalToSimplifiedEnabled = true,
            TranslationCustomReplacements = TextReplacementSnapshot.Serialize(
                [new TextReplacementRule("奥利弗", "Oliver")])
        };
        var originalStep = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = originalId,
            StepType = JobStepType.Translate,
            Sequence = 0,
            Status = JobStepStatus.Failed,
            ToolName = "VideoCaptioner"
        };
        repository.Steps[originalStep.Id] = originalStep;
        repository.Items[seeded.ItemId].Status = PlaylistItemStatus.Failed;
        await using var service = new DownloadJobService(
            repository,
            new StubSettings
            {
                VideoCaptionerPath = workspace.ExecutablePath,
                LlmProfiles = [profile]
            },
            new StubDownloader(),
            new MemoryLogWriter(),
            translationService: new StubTranslationService(_ => Task.FromResult(
                new SubtitleTranslationResult(false, null, "not called", null, 0, 0, 0, null, TimeSpan.Zero))));

        var result = await service.RetryJobAsync(originalId);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var retry = repository.Jobs[result.JobId];
        Assert.NotEqual(originalId, retry.Id);
        Assert.Equal(2, retry.AttemptNumber);
        Assert.Equal(originalId, retry.RetryOfJobId);
        Assert.Equal(originalId, repository.Jobs[originalId].Id);
        Assert.Equal(profile.Id, retry.TranslationProfileId);
        Assert.Equal(profile.ApiBase, retry.TranslationApiBase);
        Assert.Equal(profile.Model, retry.TranslationModel);
        Assert.Equal(30, retry.TranslationBatchSize);
        Assert.Equal(7, retry.TranslationThreadCount);
        Assert.Equal("snapshot prompt", retry.TranslationPrompt);
        Assert.True(retry.TranslationCustomReplacementsEnabled);
        Assert.False(retry.TranslationSanitizeEnabled);
        Assert.True(retry.TranslationTraditionalToSimplifiedEnabled);
        Assert.Equal(
            [new TextReplacementRule("奥利弗", "Oliver")],
            TextReplacementSnapshot.Deserialize(retry.TranslationCustomReplacements));
        Assert.Null(retry.TranslationOutputPath);
        var retryStep = Assert.Single(await repository.GetStepsAsync(retry.Id));
        Assert.Equal(JobStepType.Translate, retryStep.StepType);
        Assert.Equal(JobStepStatus.Queued, retryStep.Status);
    }

    private static TaskWorkflowOptions DownloadWorkflow(DownloadJobOptions options) =>
        new(options, Transcribe: false, TranscriptionJobOptions.Default);

    private static TaskWorkflowOptions TranscriptionOnly(TranscriptionJobOptions? options = null) =>
        new(
            new DownloadJobOptions
            {
                DownloadVideo = false,
                DownloadThumbnail = false,
                DownloadDescription = false
            },
            Transcribe: true,
            options ?? TranscriptionJobOptions.Default);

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
        public bool ThrowOnDelete { get; set; }
        private readonly Dictionary<Guid, Playlist> _playlists = [];
        public Dictionary<Guid, DownloadJob> Jobs { get; } = [];
        public Dictionary<Guid, PlaylistItem> Items { get; } = [];
        public Dictionary<Guid, JobStep> Steps { get; } = [];

        public SeedData Seed(
            string? workingDirectory = null,
            string? subtitleDirectory = null,
            string? translationPrompt = null)
        {
            var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            var playlist = new Playlist
            {
                Id = Guid.NewGuid(),
                Name = "Jobs",
                WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
                SubtitleDirectory = subtitleDirectory,
                TranslationPromptTemplate = translationPrompt,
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
            IReadOnlyList<JobStep> initialSteps,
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
            foreach (var initialStep in initialSteps)
            {
                Steps[initialStep.Id] = Clone(initialStep);
            }

            item.Status = ToItemStatus(copy.Status, initialSteps);
            item.DownloadProgressPercent = null;
            item.EtaText = null;
            return Task.FromResult(true);
        }

        public Task<DownloadJob?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Jobs.TryGetValue(id, out var job) ? Clone(job) : null);

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (ThrowOnDelete)
            {
                throw new IOException("模拟的数据库错误。");
            }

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

        public Task<PlaylistItemContext?> GetItemContextAsync(
            Guid playlistItemId,
            CancellationToken cancellationToken = default)
        {
            if (!Items.TryGetValue(playlistItemId, out var item) ||
                item.Video is null ||
                !_playlists.TryGetValue(item.PlaylistId, out var playlist))
            {
                return Task.FromResult<PlaylistItemContext?>(null);
            }

            return Task.FromResult<PlaylistItemContext?>(new PlaylistItemContext(playlist, item, item.Video));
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
            IReadOnlyList<JobStep>? steps = null,
            CancellationToken cancellationToken = default)
        {
            if (!Jobs.ContainsKey(job.Id))
            {
                return Task.FromResult(false);
            }

            Jobs[job.Id] = Clone(job);
            if (steps is not null)
            {
                foreach (var step in steps)
                {
                    Steps[step.Id] = Clone(step);
                }
            }

            if (Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                var storedSteps = Steps.Values
                    .Where(step => step.JobId == job.Id)
                    .OrderBy(step => step.Sequence)
                    .ToList();
                item.Status = ToItemStatus(job.Status, storedSteps);
                var activeStep = storedSteps.FirstOrDefault(step => step.Status == JobStepStatus.Running);
                var isDownloadActive = activeStep?.StepType == JobStepType.Download;
                item.DownloadProgressPercent =
                    isDownloadActive && job.Status == DownloadJobStatus.Running ? job.ProgressPercent : null;
                item.VideoProgressPercent =
                    isDownloadActive && job.Status == DownloadJobStatus.Running ? job.VideoProgressPercent : null;
                item.AudioProgressPercent =
                    isDownloadActive && job.Status == DownloadJobStatus.Running ? job.AudioProgressPercent : null;
                item.EtaText =
                    isDownloadActive && job.Status == DownloadJobStatus.Running ? job.EtaText : null;
            }

            return Task.FromResult(true);
        }

        private static PlaylistItemStatus ToItemStatus(
            DownloadJobStatus status,
            IReadOnlyList<JobStep> steps)
        {
            var ordered = steps.OrderBy(step => step.Sequence).ToList();
            var activeStage = (ordered.FirstOrDefault(step => step.Status == JobStepStatus.Running)
                               ?? ordered.FirstOrDefault(step => step.Status == JobStepStatus.Queued))?.StepType;
            return status switch
            {
                DownloadJobStatus.Pending or DownloadJobStatus.Queued => activeStage == JobStepType.Transcribe
                    ? PlaylistItemStatus.Transcribing
                    : PlaylistItemStatus.Queued,
                DownloadJobStatus.Running or DownloadJobStatus.CancelRequested => activeStage switch
                {
                    JobStepType.Transcribe => PlaylistItemStatus.Transcribing,
                    JobStepType.Translate => PlaylistItemStatus.Translating,
                    _ => PlaylistItemStatus.Downloading
                },
                DownloadJobStatus.Completed => PlaylistItemStatus.Completed,
                DownloadJobStatus.Failed => PlaylistItemStatus.Failed,
                DownloadJobStatus.Cancelled => PlaylistItemStatus.Cancelled,
                DownloadJobStatus.Interrupted => PlaylistItemStatus.Interrupted,
                _ => PlaylistItemStatus.NotDownloaded
            };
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
                        step.StartedAtUtc,
                        step.FinishedAtUtc))
                    .ToList());

        public Task<bool> UpdateProgressAsync(
            Guid jobId,
            double progressPercent,
            string? etaText,
            DateTimeOffset updatedAtUtc,
            double? videoProgressPercent = null,
            double? audioProgressPercent = null,
            CancellationToken cancellationToken = default)
        {
            if (!Jobs.TryGetValue(jobId, out var job) || job.Status != DownloadJobStatus.Running)
            {
                return Task.FromResult(false);
            }

            job.ProgressPercent = progressPercent;
            job.VideoProgressPercent = videoProgressPercent;
            job.AudioProgressPercent = audioProgressPercent;
            job.EtaText = etaText;
            if (Items.TryGetValue(job.PlaylistItemId, out var item))
            {
                item.DownloadProgressPercent = progressPercent;
                item.VideoProgressPercent = videoProgressPercent;
                item.AudioProgressPercent = audioProgressPercent;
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
                    item.VideoProgressPercent = null;
                    item.AudioProgressPercent = null;
                    item.EtaText = null;
                }
            }

            foreach (var step in Steps.Values.Where(step => running.Any(job => job.Id == step.JobId) &&
                                                              step.Status == JobStepStatus.Running))
            {
                step.Interrupt(timestampUtc, "应用在任务完成前退出，任务已标记为中断。");
            }

            foreach (var step in Steps.Values.Where(step => running.Any(job => job.Id == step.JobId) &&
                                                              step.Status == JobStepStatus.Queued))
            {
                step.Skip(timestampUtc, "任务中断，未执行。");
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
            TranscriptionVadFilter = source.TranscriptionVadFilter,
            TranscriptionUseBatched = source.TranscriptionUseBatched,
            TranscriptionModel = source.TranscriptionModel,
            TranscriptionLanguage = source.TranscriptionLanguage,
            TranscriptionOutputPath = source.TranscriptionOutputPath,
            TranslationProfileId = source.TranslationProfileId,
            TranslationProfileName = source.TranslationProfileName,
            TranslationApiBase = source.TranslationApiBase,
            TranslationModel = source.TranslationModel,
            TranslationBatchSize = source.TranslationBatchSize,
            TranslationThreadCount = source.TranslationThreadCount,
            TranslationTargetLanguage = source.TranslationTargetLanguage,
            TranslationPrompt = source.TranslationPrompt,
            TranslationCustomReplacementsEnabled = source.TranslationCustomReplacementsEnabled,
            TranslationSanitizeEnabled = source.TranslationSanitizeEnabled,
            TranslationTraditionalToSimplifiedEnabled = source.TranslationTraditionalToSimplifiedEnabled,
            TranslationCustomReplacements = source.TranslationCustomReplacements,
            TranslationOutputPath = source.TranslationOutputPath,
            CreatedAtUtc = source.CreatedAtUtc,
            StartedAtUtc = source.StartedAtUtc,
            FinishedAtUtc = source.FinishedAtUtc,
            ProgressPercent = source.ProgressPercent,
            VideoProgressPercent = source.VideoProgressPercent,
            AudioProgressPercent = source.AudioProgressPercent,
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
                AudioFormatId = source.Options.AudioFormatId,
                VideoFormatSizeBytes = source.Options.VideoFormatSizeBytes,
                AudioFormatSizeBytes = source.Options.AudioFormatSizeBytes,
                KeepIntermediateFiles = source.Options.KeepIntermediateFiles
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

    private sealed class StubTranscriber : IFasterWhisperTranscriber
    {
        private readonly Func<
            FasterWhisperTranscriptionRequest,
            Action<ProcessOutputLine>?,
            CancellationToken,
            Task<FasterWhisperTranscriptionResult>> _handler;

        public StubTranscriber(
            Func<
                FasterWhisperTranscriptionRequest,
                Action<ProcessOutputLine>?,
                CancellationToken,
                Task<FasterWhisperTranscriptionResult>> handler)
        {
            _handler = handler;
        }

        public List<FasterWhisperTranscriptionRequest> Requests { get; } = [];

        public Task<FasterWhisperTranscriptionResult> TranscribeAsync(
            FasterWhisperTranscriptionRequest request,
            Action<ProcessOutputLine>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return _handler(request, onOutputLine, cancellationToken);
        }
    }

    private sealed class TranscriptionWorkspace : IDisposable
    {
        public TranscriptionWorkspace(bool createVideo = true)
        {
            Root = Path.Combine(Path.GetTempPath(), $"diorite-transcription-tests-{Guid.NewGuid():N}");
            WorkingDirectory = Path.Combine(Root, "work");
            SubtitleDirectory = Path.Combine(Root, "subtitles");
            Directory.CreateDirectory(WorkingDirectory);
            Directory.CreateDirectory(SubtitleDirectory);
            var videoDirectory = Path.Combine(WorkingDirectory, "video-job");
            Directory.CreateDirectory(videoDirectory);
            ExecutablePath = Path.Combine(Root, "faster-whisper-xxl.exe");
            File.WriteAllText(ExecutablePath, string.Empty);
            VideoPath = Path.Combine(videoDirectory, "Job video.mp4");
            TargetSubtitlePath = Path.Combine(SubtitleDirectory, "01.srt");
            if (createVideo)
            {
                File.WriteAllText(VideoPath, "video fixture");
            }
        }

        public string Root { get; }
        public string WorkingDirectory { get; }
        public string SubtitleDirectory { get; }
        public string ExecutablePath { get; }
        public string VideoPath { get; }
        public string TargetSubtitlePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class TranslationJobWorkspace : IDisposable
    {
        public TranslationJobWorkspace(bool createVideo = false)
        {
            Root = Path.Combine(Path.GetTempPath(), $"diorite-translation-job-tests-{Guid.NewGuid():N}");
            WorkingDirectory = Path.Combine(Root, "work");
            SubtitleDirectory = Path.Combine(Root, "subtitles");
            Directory.CreateDirectory(WorkingDirectory);
            Directory.CreateDirectory(SubtitleDirectory);
            ExecutablePath = Path.Combine(Root, "VideoCaptioner.exe");
            File.WriteAllText(ExecutablePath, string.Empty);
            FasterWhisperPath = Path.Combine(Root, "faster-whisper-xxl.exe");
            File.WriteAllText(FasterWhisperPath, string.Empty);
            VideoPath = Path.Combine(WorkingDirectory, "video-job", "Job video.mp4");
            if (createVideo)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(VideoPath)!);
                File.WriteAllText(VideoPath, "video fixture");
            }
            EnglishSubtitlePath = Path.Combine(SubtitleDirectory, "01.srt");
            ChineseSubtitlePath = Path.Combine(SubtitleDirectory, "01-zh.srt");
            if (!createVideo)
            {
                File.WriteAllText(
                    EnglishSubtitlePath,
                    "1\n00:00:00,000 --> 00:00:01,000\nHello\n\n2\n00:00:02,000 --> 00:00:03,000\nWorld\n",
                    Encoding.UTF8);
            }
        }

        public string Root { get; }
        public string WorkingDirectory { get; }
        public string SubtitleDirectory { get; }
        public string ExecutablePath { get; }
        public string FasterWhisperPath { get; }
        public string VideoPath { get; }
        public string EnglishSubtitlePath { get; }
        public string ChineseSubtitlePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class StubTranslationService(
        Func<SubtitleTranslationRequest, Task<SubtitleTranslationResult>> handler) : ISubtitleTranslationService
    {
        public List<SubtitleTranslationRequest> Requests { get; } = [];

        public Task<SubtitleTranslationResult> TranslateAsync(
            SubtitleTranslationRequest request,
            Action<ProcessOutputLine>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return handler(request);
        }
    }

    private sealed class StubSettings : IAppSettingsService
    {
        public string? FasterWhisperPath { get; init; }
        public string? VideoCaptionerPath { get; init; }
        public int LlmBatchSize { get; init; } = LlmTranslationSettingsValidation.DefaultBatchSize;
        public int LlmThreadCount { get; init; } = LlmTranslationSettingsValidation.DefaultThreadCount;
        public bool TaskCompletionNotificationEnabled { get; init; } = true;
        public LlmTranslationProfile[] LlmProfiles { get; set; } = [];
        public TextReplacementRule[] TextReplacementRules { get; init; } = [];

        public string SettingsFilePath => "mem://settings";
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AppSettings.Default with
            {
                FasterWhisperPath = FasterWhisperPath,
                VideoCaptionerPath = VideoCaptionerPath,
                LlmBatchSize = LlmBatchSize,
                LlmThreadCount = LlmThreadCount,
                TaskCompletionNotificationEnabled = TaskCompletionNotificationEnabled,
                LlmProfiles = LlmProfiles,
                TextReplacementRules = TextReplacementRules
            });
        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingNotifier : IJobCompletionNotifier
    {
        private readonly List<JobCompletionNotification> _items = [];

        public IReadOnlyList<JobCompletionNotification> Items
        {
            get
            {
                lock (_items)
                {
                    return [.. _items];
                }
            }
        }

        public void NotifyJobCompleted(JobCompletionNotification notification)
        {
            lock (_items)
            {
                _items.Add(notification);
            }
        }
    }

    private sealed class MemoryLogWriter : IJobLogWriter
    {
        private readonly Dictionary<string, StringBuilder> _logs = [];
        private readonly object _sync = new();

        public bool FailLogDeletion { get; init; }

        public string GetLogPath(Guid jobId) => $"mem://jobs/{jobId:N}.log";

        public bool Exists(string logPath)
        {
            lock (_sync)
            {
                return _logs.ContainsKey(logPath);
            }
        }

        public Task AppendAsync(string logPath, string content, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                if (!_logs.TryGetValue(logPath, out var builder))
                {
                    builder = new StringBuilder();
                    _logs[logPath] = builder;
                }

                builder.Append(content);
            }

            return Task.CompletedTask;
        }

        public Task<JobLogDeletionResult> DeleteJobLogsAsync(
            Guid jobId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailLogDeletion)
            {
                return Task.FromResult(JobLogDeletionResult.Failure("无法删除日志文件：模拟的日志占用错误。"));
            }

            lock (_sync)
            {
                var taskLog = GetLogPath(jobId);
                _logs.Remove(taskLog);

                var stepLogPrefix = $"mem://jobs/{jobId:N}/";
                foreach (var stepLog in _logs.Keys.Where(key => key.StartsWith(stepLogPrefix, StringComparison.Ordinal)).ToList())
                {
                    _logs.Remove(stepLog);
                }
            }

            return Task.FromResult(JobLogDeletionResult.Success());
        }

        public string Get(Guid jobId)
        {
            lock (_sync)
            {
                return _logs.TryGetValue(GetLogPath(jobId), out var builder) ? builder.ToString() : string.Empty;
            }
        }

        public string GetAt(string logPath)
        {
            lock (_sync)
            {
                return _logs.TryGetValue(logPath, out var builder) ? builder.ToString() : string.Empty;
            }
        }
    }
}
