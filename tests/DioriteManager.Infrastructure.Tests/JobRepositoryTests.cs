using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Videos;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class JobRepositoryTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-job-tests-{Guid.NewGuid():N}");

    private readonly string _databasePath;
    private readonly ServiceProvider _provider;

    public JobRepositoryTests()
    {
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
    public async Task JobRepository_PersistsQueueProgressAndCompletionAndMirrorsToItem()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now
        };
        Assert.True(await repository.AddAsync(job, [CreateDownloadStep(job)]));
        Assert.Equal(seeded.VideoIds[0], job.VideoId);
        Assert.True(await repository.HasActiveJobAsync(seeded.ItemIds[0]));
        Assert.Single(await repository.GetQueuedAsync());
        Assert.Equal(PlaylistItemStatus.Queued, (await GetItemAsync(seeded.ItemIds[0])).Status);

        var context = await repository.GetContextAsync(job.Id);
        Assert.NotNull(context);
        Assert.Equal("video-0", context!.Video.ExternalId);

        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = now.AddSeconds(1);
        job.ProgressPercent = 0;
        Assert.True(await repository.UpdateAsync(job));
        Assert.Equal(PlaylistItemStatus.Downloading, (await GetItemAsync(seeded.ItemIds[0])).Status);

        Assert.True(await repository.UpdateProgressAsync(job.Id, 45.5, "8:30", now.AddSeconds(2)));
        var progressedItem = await GetItemAsync(seeded.ItemIds[0]);
        Assert.Equal(45.5, progressedItem.DownloadProgressPercent);
        Assert.Equal("8:30", progressedItem.EtaText);
        var progressedJob = await repository.GetAsync(job.Id);
        Assert.Equal(45.5, progressedJob!.ProgressPercent);

        job.Status = DownloadJobStatus.Completed;
        job.ProgressPercent = 100;
        job.FinishedAtUtc = now.AddMinutes(1);
        Assert.True(await repository.UpdateAsync(job));
        var completedItem = await GetItemAsync(seeded.ItemIds[0]);
        Assert.Equal(PlaylistItemStatus.Completed, completedItem.Status);
        Assert.Null(completedItem.DownloadProgressPercent);
        Assert.Null(completedItem.EtaText);
        Assert.False(await repository.HasActiveJobAsync(seeded.ItemIds[0]));
        Assert.Empty(await repository.GetQueuedAsync());
    }

    [Fact]
    public async Task JobRepository_PreventsDuplicateActiveJobsAndRecoversOnlyInterruptedStates()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 2);
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        var running = new DownloadJob { Id = Guid.NewGuid(), PlaylistId = seeded.PlaylistId, PlaylistItemId = seeded.ItemIds[0], CreatedAtUtc = now };
        Assert.True(await repository.AddAsync(running, [CreateDownloadStep(running)]));
        running.Status = DownloadJobStatus.Running;
        running.StartedAtUtc = now;
        await repository.UpdateAsync(running);

        var duplicate = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now
        };
        Assert.False(await repository.AddAsync(duplicate, [CreateDownloadStep(duplicate)]));

        var queued = new DownloadJob { Id = Guid.NewGuid(), PlaylistId = seeded.PlaylistId, PlaylistItemId = seeded.ItemIds[1], CreatedAtUtc = now.AddSeconds(1) };
        Assert.True(await repository.AddAsync(queued, [CreateDownloadStep(queued)]));

        Assert.Equal(1, await repository.MarkInterruptedAsync(now.AddMinutes(1)));
        Assert.Single(await repository.GetInterruptedPendingRecoveryAsync());

        var recovered = await repository.GetAsync(running.Id);
        Assert.Equal(DownloadJobStatus.Interrupted, recovered!.Status);
        Assert.NotNull(recovered.ErrorSummary);
        Assert.Equal(PlaylistItemStatus.Interrupted, (await GetItemAsync(seeded.ItemIds[0])).Status);
        var pendingRecovery = Assert.Single(await repository.GetInterruptedPendingRecoveryAsync());
        await repository.SetRecoveryNoteAsync(pendingRecovery.Id, "检查到候选输出文件，未确认完整性。");
        Assert.Empty(await repository.GetInterruptedPendingRecoveryAsync());
        var checkedJob = await repository.GetAsync(running.Id);
        Assert.True(checkedJob!.RecoveryChecked);
        Assert.Equal("检查到候选输出文件，未确认完整性。", checkedJob.ErrorSummary);
        Assert.Equal(PlaylistItemStatus.Interrupted, (await GetItemAsync(seeded.ItemIds[0])).Status);
        Assert.Equal(DownloadJobStatus.Queued, (await repository.GetAsync(queued.Id))!.Status);
        Assert.Equal(PlaylistItemStatus.Queued, (await GetItemAsync(seeded.ItemIds[1])).Status);
        Assert.Single(await repository.GetQueuedAsync());
    }

    [Fact]
    public async Task JobRepository_PersistsRetryAttemptExitCodeAndSummaryProjection()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var previousJobId = Guid.NewGuid();
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now,
            AttemptNumber = 2,
            RetryOfJobId = previousJobId,
            Options = new DownloadJobOptions
            {
                VideoFormatId = "313",
                AudioFormatId = "251",
                VideoFormatSizeBytes = 100L * 1024 * 1024,
                AudioFormatSizeBytes = 10L * 1024 * 1024,
                KeepIntermediateFiles = true
            }
        };
        Assert.True(await repository.AddAsync(job, [CreateDownloadStep(job)]));
        job.Status = DownloadJobStatus.Failed;
        job.StartedAtUtc = now.AddSeconds(1);
        job.FinishedAtUtc = now.AddSeconds(5);
        job.ProgressPercent = 42;
        job.EtaText = "1:00";
        job.ErrorSummary = "simulated failure";
        job.LogPath = Path.Combine(_tempDirectory, "job.log");
        job.ExitCode = 1;
        Assert.True(await repository.UpdateAsync(job));

        var reloaded = await repository.GetAsync(job.Id);
        Assert.Equal(2, reloaded!.AttemptNumber);
        Assert.Equal(previousJobId, reloaded.RetryOfJobId);
        Assert.Equal(1, reloaded.ExitCode);
        Assert.Equal("313", reloaded.Options.VideoFormatId);
        Assert.Equal("251", reloaded.Options.AudioFormatId);
        Assert.Equal(100L * 1024 * 1024, reloaded.Options.VideoFormatSizeBytes);
        Assert.Equal(10L * 1024 * 1024, reloaded.Options.AudioFormatSizeBytes);
        Assert.True(reloaded.Options.KeepIntermediateFiles);
        Assert.Equal(2, await repository.GetMaxAttemptNumberAsync(seeded.ItemIds[0]));
        var summary = Assert.Single(await repository.GetRecentSummariesAsync(5));
        Assert.Equal(job.Id, summary.Id);
        Assert.Equal("Video 0", summary.VideoTitle);
        Assert.Equal(2, summary.AttemptNumber);
        Assert.Equal(1, summary.ExitCode);
        Assert.Equal("simulated failure", summary.ErrorSummary);
        Assert.Equal(previousJobId, summary.RetryOfJobId);
    }

    [Fact]
    public async Task PlaylistRepository_ReassignsCodesAndPersistsCustomPlaceholder()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var seeded = await SeedAsync(itemCount: 4);
        var playlistRepository = _provider.GetRequiredService<IPlaylistRepository>();
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        Assert.True(await playlistRepository.UpdateItemMetadataAsync(
            seeded.PlaylistId, seeded.ItemIds[1], "05", "2026-12-07", now));
        var loaded = await playlistRepository.GetByIdWithItemsAsync(seeded.PlaylistId);
        Assert.Equal(["01", "05", "06", "07"], loaded!.Items.OrderBy(item => item.Position).Select(item => item.Code).ToArray());
        var edited = loaded.Items.Single(item => item.Id == seeded.ItemIds[1]);
        Assert.True(edited.IsCodeCustom);
        Assert.Equal("2026-12-07", edited.CustomPlaceholder);

        Assert.True(await playlistRepository.UpdateItemMetadataAsync(
            seeded.PlaylistId, seeded.ItemIds[2], "af", null, now.AddMinutes(1)));
        Assert.False(await playlistRepository.UpdateItemMetadataAsync(
            seeded.PlaylistId, seeded.ItemIds[3], "af", null, now.AddMinutes(2)));

        Assert.True(await playlistRepository.UpdateItemMetadataAsync(
            seeded.PlaylistId, seeded.ItemIds[1], null, "  ", now.AddMinutes(3)));
        loaded = await playlistRepository.GetByIdWithItemsAsync(seeded.PlaylistId);
        Assert.Equal(["01", "02", "af", "03"], loaded!.Items.OrderBy(item => item.Position).Select(item => item.Code).ToArray());
        Assert.False(loaded.Items.Single(item => item.Id == seeded.ItemIds[1]).IsCodeCustom);
        Assert.Null(loaded.Items.Single(item => item.Id == seeded.ItemIds[1]).CustomPlaceholder);
    }

    [Fact]
    public async Task PlaylistRepository_StatusAndRemoveRejectActiveJobThenRecalculateCodes()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var seeded = await SeedAsync(itemCount: 3);
        var playlistRepository = _provider.GetRequiredService<IPlaylistRepository>();
        var jobRepository = _provider.GetRequiredService<IJobRepository>();
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        Assert.True(await playlistRepository.UpdateItemMetadataAsync(
            seeded.PlaylistId, seeded.ItemIds[1], "af", null, now));
        Assert.True(await playlistRepository.UpdateItemStatusAsync(
            seeded.PlaylistId, seeded.ItemIds[0], PlaylistItemStatus.Completed, now));
        Assert.Equal(PlaylistItemStatus.Completed, (await GetItemAsync(seeded.ItemIds[0])).Status);

        var job = new DownloadJob { Id = Guid.NewGuid(), PlaylistId = seeded.PlaylistId, PlaylistItemId = seeded.ItemIds[0], CreatedAtUtc = now };
        Assert.True(await jobRepository.AddAsync(job, [CreateDownloadStep(job)]));
        Assert.False(await playlistRepository.UpdateItemStatusAsync(
            seeded.PlaylistId, seeded.ItemIds[0], PlaylistItemStatus.NotDownloaded, now));
        Assert.False(await playlistRepository.RemoveItemAsync(seeded.PlaylistId, seeded.ItemIds[0], now));

        Assert.True(await playlistRepository.RemoveItemAsync(seeded.PlaylistId, seeded.ItemIds[1], now));
        var loaded = await playlistRepository.GetByIdWithItemsAsync(seeded.PlaylistId);
        Assert.Equal(2, loaded!.Items.Count);
        Assert.Equal(["01", "02"], loaded.Items.OrderBy(item => item.Position).Select(item => item.Code).ToArray());
    }

    [Fact]
    public async Task JobRepository_PersistsStepWithJobAndInterruptsUnfinishedStep()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now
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
        var queued = Assert.Single(await repository.GetStepsAsync(job.Id));
        Assert.Equal(JobStepStatus.Queued, queued.Status);

        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = now;
        job.LogPath = @"C:\logs\job.log";
        step.Begin(now);
        Assert.True(await repository.UpdateAsync(job, [step]));
        var summary = Assert.Single(await repository.GetStepSummariesAsync([job.Id]));
        Assert.Equal(JobStepStatus.Running, summary.Status);

        Assert.Equal(1, await repository.MarkInterruptedAsync(now.AddMinutes(1)));
        var interrupted = Assert.Single(await repository.GetStepsAsync(job.Id));
        Assert.Equal(JobStepStatus.Interrupted, interrupted.Status);
        Assert.Equal(now.AddMinutes(1), interrupted.FinishedAtUtc);
        Assert.NotNull(interrupted.ErrorSummary);
        Assert.Equal(DownloadJobStatus.Interrupted, (await repository.GetAsync(job.Id))!.Status);
    }

    [Fact]
    public async Task JobRepository_RemoveRejectsActiveAndCascadesFinishedJobStepsWithoutChangingItem()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 23, 4, 0, 0, TimeSpan.Zero);
        var logPath = Path.Combine(_tempDirectory, "logs", "finished-job.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        await File.WriteAllTextAsync(logPath, "log fixture");
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now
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

        job.Status = DownloadJobStatus.Running;
        step.Begin(now);
        Assert.True(await repository.UpdateAsync(job, [step]));
        Assert.False(await repository.DeleteAsync(job.Id));
        Assert.NotNull(await repository.GetAsync(job.Id));

        job.Status = DownloadJobStatus.Completed;
        job.FinishedAtUtc = now.AddMinutes(1);
        job.ProgressPercent = 100;
        job.ExitCode = 0;
        job.LogPath = logPath;
        step.Complete(JobStepStatus.Succeeded, job.FinishedAtUtc.Value, 0, null);
        Assert.True(await repository.UpdateAsync(job, [step]));

        Assert.True(await repository.DeleteAsync(job.Id));
        Assert.Null(await repository.GetAsync(job.Id));
        Assert.Empty(await repository.GetStepsAsync(job.Id));
        Assert.True(File.Exists(logPath));
        var item = await GetItemAsync(seeded.ItemIds[0]);
        Assert.Equal(PlaylistItemStatus.Completed, item.Status);
        Assert.Null(item.DownloadProgressPercent);
    }

    [Fact]
    public async Task JobRepository_PersistsTranscriptionKindOptionsAndOutputPath()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 23, 6, 0, 0, TimeSpan.Zero);
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            TranscriptionVadFilter = false,
            TranscriptionUseBatched = true,
            TranscriptionModel = "small.en",
            TranscriptionLanguage = "Chinese",
            CreatedAtUtc = now
        };
        var step = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Transcribe,
            Sequence = 0,
            Status = JobStepStatus.Queued,
            ToolName = "faster-whisper-xxl"
        };

        Assert.True(await repository.AddAsync(job, [step]));
        Assert.Equal(PlaylistItemStatus.Transcribing, (await GetItemAsync(seeded.ItemIds[0])).Status);

        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = now;
        job.TranscriptionOutputPath = @"C:\Subtitles\01.srt";
        step.Begin(now);
        Assert.True(await repository.UpdateAsync(job, [step]));
        var reloaded = await repository.GetAsync(job.Id);
        Assert.NotNull(reloaded);
        Assert.False(reloaded!.TranscriptionVadFilter);
        Assert.True(reloaded.TranscriptionUseBatched);
        Assert.Equal("small.en", reloaded.TranscriptionModel);
        Assert.Equal("Chinese", reloaded.TranscriptionLanguage);
        Assert.Equal(@"C:\Subtitles\01.srt", reloaded.TranscriptionOutputPath);
        Assert.Equal(PlaylistItemStatus.Transcribing, (await GetItemAsync(seeded.ItemIds[0])).Status);

        job.Status = DownloadJobStatus.Completed;
        job.FinishedAtUtc = now.AddMinutes(1);
        job.ExitCode = unchecked((int)0xC0000409);
        step.Complete(JobStepStatus.SucceededWithWarning, job.FinishedAtUtc.Value, job.ExitCode, "known crash on exit");
        Assert.True(await repository.UpdateAsync(job, [step]));

        var summary = Assert.Single(await repository.GetRecentSummariesAsync(5));
        var savedStep = Assert.Single(await repository.GetStepsAsync(job.Id));
        Assert.Equal(JobStepStatus.SucceededWithWarning, savedStep.Status);
        Assert.Equal(unchecked((int)0xC0000409), savedStep.ExitCode);
        Assert.Equal(PlaylistItemStatus.Completed, (await GetItemAsync(seeded.ItemIds[0])).Status);
    }

    [Fact]
    public async Task JobRepository_PersistsWorkflowStagesAndMirrorsActiveStageToPlaylistItem()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 24, 5, 0, 0, TimeSpan.Zero);
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            Options = new DownloadJobOptions { VideoFormatId = "137", AudioFormatId = "140" },
            TranscriptionVadFilter = false,
            TranscriptionUseBatched = true,
            CreatedAtUtc = now
        };
        var downloadStep = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Download,
            Sequence = 0,
            ToolName = "yt-dlp"
        };
        var transcriptionStep = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Transcribe,
            Sequence = 1,
            ToolName = "faster-whisper-xxl"
        };

        Assert.True(await repository.AddAsync(job, [downloadStep, transcriptionStep]));
        Assert.Equal(PlaylistItemStatus.Queued, (await GetItemAsync(seeded.ItemIds[0])).Status);
        Assert.Equal(2, (await repository.GetStepsAsync(job.Id)).Count);

        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = now;
        downloadStep.Begin(now);
        Assert.True(await repository.UpdateAsync(job, [downloadStep, transcriptionStep]));
        Assert.Equal(PlaylistItemStatus.Downloading, (await GetItemAsync(seeded.ItemIds[0])).Status);
        Assert.True(await repository.UpdateProgressAsync(job.Id, 35, "2:00", now.AddSeconds(1)));
        Assert.Equal(35, (await GetItemAsync(seeded.ItemIds[0])).DownloadProgressPercent);

        Assert.True(await repository.UpdateProgressAsync(
            job.Id,
            62.5,
            "0:07",
            now.AddSeconds(1),
            videoProgressPercent: 100,
            audioProgressPercent: 25));
        var itemWhileDownloading = await GetItemAsync(seeded.ItemIds[0]);
        Assert.Equal(62.5, itemWhileDownloading.DownloadProgressPercent);
        Assert.Equal(100, itemWhileDownloading.VideoProgressPercent);
        Assert.Equal(25, itemWhileDownloading.AudioProgressPercent);
        Assert.Equal("0:07", itemWhileDownloading.EtaText);
        var summaryWhileDownloading = Assert.Single(await repository.GetRecentSummariesAsync(5));
        Assert.Equal(62.5, summaryWhileDownloading.ProgressPercent);
        Assert.Equal(100, summaryWhileDownloading.VideoProgressPercent);
        Assert.Equal(25, summaryWhileDownloading.AudioProgressPercent);

        downloadStep.Complete(JobStepStatus.Succeeded, now.AddSeconds(2), 0, null);
        transcriptionStep.Begin(now.AddSeconds(3));
        job.ProgressPercent = null;
        Assert.True(await repository.UpdateAsync(job, [downloadStep, transcriptionStep]));
        var itemWhileTranscribing = await GetItemAsync(seeded.ItemIds[0]);
        Assert.Equal(PlaylistItemStatus.Transcribing, itemWhileTranscribing.Status);
        Assert.Null(itemWhileTranscribing.DownloadProgressPercent);
        Assert.Null(itemWhileTranscribing.VideoProgressPercent);
        Assert.Null(itemWhileTranscribing.AudioProgressPercent);
        Assert.Null(itemWhileTranscribing.EtaText);

        transcriptionStep.Complete(JobStepStatus.Succeeded, now.AddMinutes(1), 0, null);
        job.Status = DownloadJobStatus.Completed;
        job.FinishedAtUtc = now.AddMinutes(1);
        Assert.True(await repository.UpdateAsync(job, [downloadStep, transcriptionStep]));

        var savedSteps = await repository.GetStepsAsync(job.Id);
        Assert.Equal([JobStepType.Download, JobStepType.Transcribe], savedSteps.Select(step => step.StepType));
        Assert.All(savedSteps, step => Assert.Equal(JobStepStatus.Succeeded, step.Status));
        Assert.Equal(PlaylistItemStatus.Completed, (await GetItemAsync(seeded.ItemIds[0])).Status);
        var summary = Assert.Single(await repository.GetRecentSummariesAsync(5));
        var stepSummaries = await repository.GetStepSummariesAsync([job.Id]);
        Assert.Equal(2, stepSummaries.Count);
        Assert.Equal("137", (await repository.GetAsync(job.Id))!.Options.VideoFormatId);
    }

    [Fact]
    public async Task JobRepository_InterruptsRunningWorkflowStepAndSkipsFutureStages()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var repository = _provider.GetRequiredService<IJobRepository>();
        var seeded = await SeedAsync(itemCount: 1);
        var now = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = seeded.PlaylistId,
            PlaylistItemId = seeded.ItemIds[0],
            CreatedAtUtc = now
        };
        var download = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Download,
            Sequence = 0,
            ToolName = "yt-dlp"
        };
        var transcribe = new JobStep
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            StepType = JobStepType.Transcribe,
            Sequence = 1,
            ToolName = "faster-whisper-xxl"
        };
        Assert.True(await repository.AddAsync(job, [download, transcribe]));
        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = now;
        download.Begin(now);
        Assert.True(await repository.UpdateAsync(job, [download, transcribe]));

        Assert.Equal(1, await repository.MarkInterruptedAsync(now.AddMinutes(1)));

        var steps = await repository.GetStepsAsync(job.Id);
        Assert.Equal(JobStepStatus.Interrupted, steps[0].Status);
        Assert.Equal(JobStepStatus.Skipped, steps[1].Status);
        Assert.Null(steps[1].StartedAtUtc);
        Assert.Contains("未执行", steps[1].ErrorSummary);
        Assert.Equal(DownloadJobStatus.Interrupted, (await repository.GetAsync(job.Id))!.Status);
        Assert.Equal(PlaylistItemStatus.Interrupted, (await GetItemAsync(seeded.ItemIds[0])).Status);
    }

    private static JobStep CreateDownloadStep(DownloadJob job) => new()
    {
        Id = Guid.NewGuid(),
        JobId = job.Id,
        StepType = JobStepType.Download,
        Sequence = 0,
        Status = JobStepStatus.Queued,
        ToolName = "yt-dlp"
    };

    private async Task<SeededPlaylist> SeedAsync(int itemCount)
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var playlist = new Playlist
        {
            Id = Guid.NewGuid(),
            Name = $"Jobs {Guid.NewGuid():N}",
            WorkingDirectory = _tempDirectory,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        db.Playlists.Add(playlist);
        var itemIds = new List<Guid>();
        var videoIds = new List<Guid>();
        for (var index = 0; index < itemCount; index++)
        {
            var video = new Video
            {
                Id = Guid.NewGuid(),
                ExternalId = $"video-{index}",
                Title = $"Video {index}",
                Duration = TimeSpan.FromMinutes(index + 1)
            };
            db.Videos.Add(video);
            db.PlaylistItems.Add(new PlaylistItem
            {
                Id = Guid.NewGuid(),
                PlaylistId = playlist.Id,
                VideoId = video.Id,
                Code = (index + 1).ToString("D2"),
                Position = index + 1,
                Status = PlaylistItemStatus.NotDownloaded,
                AddedAtUtc = now
            });
            videoIds.Add(video.Id);
        }

        await db.SaveChangesAsync();
        await using var query = await factory.CreateDbContextAsync();
        var items = await query.PlaylistItems.Where(item => item.PlaylistId == playlist.Id).OrderBy(item => item.Position).ToListAsync();
        return new SeededPlaylist(playlist.Id, items.Select(item => item.Id).ToArray(), videoIds);
    }

    private async Task<PlaylistItem> GetItemAsync(Guid itemId)
    {
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        return await db.PlaylistItems.AsNoTracking().SingleAsync(item => item.Id == itemId);
    }

    private sealed record SeededPlaylist(Guid PlaylistId, Guid[] ItemIds, List<Guid> VideoIds);
}
