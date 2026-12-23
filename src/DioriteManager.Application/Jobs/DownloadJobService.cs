using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Jobs;

public interface IDownloadJobService
{
    /// <summary>
    /// Raised on a background thread whenever task state or progress changed for a playlist.
    /// Consumers must marshal to their UI thread before touching controls.
    /// </summary>
    event Action<Guid>? PlaylistChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<DownloadJobCreateResult> CreateDownloadJobAsync(
        Guid playlistId,
        Guid playlistItemId,
        DownloadJobOptions options,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> CancelJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> RetryJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> RemoveJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<DownloadJob?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadJobSummary>> GetRecentJobsAsync(
        int take,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobStepSummary>> GetJobStepsAsync(
        IReadOnlyCollection<Guid> jobIds,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists queued download tasks, runs a bounded in-process worker queue, mirrors
/// progress to the owning playlist item, and handles cancellation / retry attempts.
/// Two workers is the documented default for the yt-dlp download task category.
/// </summary>
public sealed class DownloadJobService : IDownloadJobService, IAsyncDisposable
{
    private const int DownloadWorkerCount = 2;
    private const int QueueCapacity = 64;
    public const int MaxStreamedOutputCharacters = 2_000_000;
    private static readonly TimeSpan ProgressWriteInterval = TimeSpan.FromMilliseconds(250);

    private readonly IJobRepository _jobRepository;
    private readonly IAppSettingsService _settingsService;
    private readonly IYtDlpDownloader _downloader;
    private readonly IJobLogWriter _logWriter;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<Guid> _queue = Channel.CreateBounded<Guid>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = false,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _runningJobs = new();
    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private Task[]? _workers;
    private int _started;

    public event Action<Guid>? PlaylistChanged;

    public DownloadJobService(
        IJobRepository jobRepository,
        IAppSettingsService settingsService,
        IYtDlpDownloader downloader,
        IJobLogWriter logWriter,
        TimeProvider? timeProvider = null)
    {
        _jobRepository = jobRepository;
        _settingsService = settingsService;
        _downloader = downloader;
        _logWriter = logWriter;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _started) != 0)
        {
            return;
        }

        await _jobRepository.MarkInterruptedAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await AnnotateInterruptedJobsAsync(cancellationToken).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        _workers = Enumerable.Range(0, DownloadWorkerCount)
            .Select(_ => Task.Run(() => WorkerLoopAsync(_shutdown.Token)))
            .ToArray();

        var queuedJobs = await _jobRepository.GetQueuedAsync(cancellationToken).ConfigureAwait(false);
        foreach (var queuedJob in queuedJobs)
        {
            await _queue.Writer.WriteAsync(queuedJob.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<DownloadJobCreateResult> CreateDownloadJobAsync(
        Guid playlistId,
        Guid playlistItemId,
        DownloadJobOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var validationError = DownloadJobValidation.ValidateForCreation(options);
        if (validationError is not null)
        {
            return DownloadJobCreateResult.Failure(validationError);
        }

        if (await _jobRepository.HasActiveJobAsync(playlistItemId, cancellationToken).ConfigureAwait(false))
        {
            return DownloadJobCreateResult.Failure("该视频已有排队中或进行中的任务。");
        }

        var job = new DownloadJob
        {
            Id = Guid.NewGuid(),
            PlaylistId = playlistId,
            PlaylistItemId = playlistItemId,
            Options = CloneOptions(options),
            Status = DownloadJobStatus.Queued,
            CreatedAtUtc = _timeProvider.GetUtcNow()
        };

        var step = CreateDownloadStep(job.Id);
        if (!await _jobRepository.AddAsync(job, step, cancellationToken).ConfigureAwait(false))
        {
            return DownloadJobCreateResult.Failure("无法创建任务：视频不存在，或该视频已有进行中的任务。");
        }

        NotifyPlaylistChanged(job.PlaylistId);
        await _queue.Writer.WriteAsync(job.Id, cancellationToken).ConfigureAwait(false);
        return DownloadJobCreateResult.Success(job.Id);
    }

    public async Task<DownloadJobOperationResult> CancelJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await _transitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var job = await _jobRepository.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return DownloadJobOperationResult.Failure("未找到要取消的任务。");
            }

            if (job.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued)
            {
                job.Status = DownloadJobStatus.Cancelled;
                job.FinishedAtUtc = _timeProvider.GetUtcNow();
                job.ProgressPercent = null;
                job.EtaText = null;
                job.ErrorSummary = "用户已取消任务。";
                var downloadStep = (await _jobRepository.GetStepsAsync(jobId, cancellationToken).ConfigureAwait(false))
                    .SingleOrDefault(step => step.StepType == JobStepType.Download);
                downloadStep?.Complete(
                    JobStepStatus.Cancelled,
                    job.FinishedAtUtc.Value,
                    downloadStep.ExitCode,
                    job.ErrorSummary);
                await _jobRepository.UpdateAsync(job, downloadStep, cancellationToken).ConfigureAwait(false);
                NotifyPlaylistChanged(job.PlaylistId);
                return DownloadJobOperationResult.Success(jobId, job.AttemptNumber);
            }

            if (job.Status == DownloadJobStatus.Running)
            {
                job.Status = DownloadJobStatus.CancelRequested;
                job.EtaText = null;
                await _jobRepository.UpdateAsync(job, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (_runningJobs.TryGetValue(jobId, out var cancellation))
                {
                    try
                    {
                        cancellation.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The worker finished between the status check and the cancel signal.
                    }
                }

                NotifyPlaylistChanged(job.PlaylistId);
                return DownloadJobOperationResult.Success(jobId, job.AttemptNumber);
            }

            return DownloadJobOperationResult.Failure("任务已结束，无法取消。");
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task<DownloadJobOperationResult> RetryJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await _transitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var original = await _jobRepository.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (original is null)
            {
                return DownloadJobOperationResult.Failure("未找到要重试的任务。");
            }

            if (original.Status is not (DownloadJobStatus.Failed or DownloadJobStatus.Cancelled or DownloadJobStatus.Interrupted))
            {
                return DownloadJobOperationResult.Failure("只有失败、已取消或已中断的任务可以重试。");
            }

            if (await _jobRepository.HasActiveJobAsync(original.PlaylistItemId, cancellationToken).ConfigureAwait(false))
            {
                return DownloadJobOperationResult.Failure("该视频已有排队中或进行中的任务。");
            }

            var nextAttempt = Math.Max(
                original.AttemptNumber + 1,
                await _jobRepository.GetMaxAttemptNumberAsync(original.PlaylistItemId, cancellationToken).ConfigureAwait(false) + 1);
            var retry = new DownloadJob
            {
                Id = Guid.NewGuid(),
                PlaylistId = original.PlaylistId,
                PlaylistItemId = original.PlaylistItemId,
                VideoId = original.VideoId,
                Options = CloneOptions(original.Options),
                Status = DownloadJobStatus.Queued,
                AttemptNumber = nextAttempt,
                RetryOfJobId = original.Id,
                CreatedAtUtc = _timeProvider.GetUtcNow()
            };

            var retryStep = CreateDownloadStep(retry.Id);
            if (!await _jobRepository.AddAsync(retry, retryStep, cancellationToken).ConfigureAwait(false))
            {
                return DownloadJobOperationResult.Failure("无法重试任务：视频不存在或已有进行中的任务。");
            }

            NotifyPlaylistChanged(retry.PlaylistId);
            await _queue.Writer.WriteAsync(retry.Id, cancellationToken).ConfigureAwait(false);
            return DownloadJobOperationResult.Success(retry.Id, retry.AttemptNumber);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task<DownloadJobOperationResult> RemoveJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await _transitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var job = await _jobRepository.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return DownloadJobOperationResult.Failure("未找到要移除的任务记录。");
            }

            if (job.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
                DownloadJobStatus.Running or DownloadJobStatus.CancelRequested)
            {
                return DownloadJobOperationResult.Failure("只能移除已经结束的任务记录。");
            }

            return await _jobRepository.RemoveAsync(jobId, cancellationToken).ConfigureAwait(false)
                ? DownloadJobOperationResult.Success(jobId, job.AttemptNumber)
                : DownloadJobOperationResult.Failure("任务记录已不存在。");
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public Task<DownloadJob?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default) =>
        _jobRepository.GetAsync(jobId, cancellationToken);

    public Task<IReadOnlyList<DownloadJobSummary>> GetRecentJobsAsync(
        int take,
        CancellationToken cancellationToken = default) =>
        _jobRepository.GetRecentSummariesAsync(take, cancellationToken);

    public Task<IReadOnlyList<JobStepSummary>> GetJobStepsAsync(
        IReadOnlyCollection<Guid> jobIds,
        CancellationToken cancellationToken = default) =>
        _jobRepository.GetStepSummariesAsync(jobIds, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        _shutdown.Cancel();
        var workers = _workers;
        if (workers is not null)
        {
            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown cancellation is the expected way workers stop.
            }
        }

        _transitionGate.Dispose();
        _shutdown.Dispose();
    }

    private async Task AnnotateInterruptedJobsAsync(CancellationToken cancellationToken)
    {
        var interruptedJobs = await _jobRepository.GetInterruptedPendingRecoveryAsync(cancellationToken).ConfigureAwait(false);
        foreach (var job in interruptedJobs)
        {
            string note;
            try
            {
                var context = await _jobRepository.GetContextAsync(job.Id, cancellationToken).ConfigureAwait(false);
                if (context?.Playlist.WorkingDirectory is not { Length: > 0 } directory ||
                    !Path.IsPathFullyQualified(directory) ||
                    !Directory.Exists(directory))
                {
                    note = "应用在任务完成前退出，任务已标记为中断。未找到可检查的工作文件夹，无法确认输出文件状态。";
                }
                else
                {
                    var inspection = DownloadOutputInspector.Inspect(directory, context.Video.ExternalId);
                    note = inspection.CompletedFiles.Count == 0 && inspection.PartialFiles.Count == 0
                        ? "应用在任务完成前退出，任务已标记为中断。未检测到此次任务的输出文件或临时文件。"
                        : $"应用在任务完成前退出，任务已标记为中断。检测到 {inspection.CompletedFiles.Count} 个候选输出文件、" +
                          $"{inspection.PartialFiles.Count} 个未完成临时文件；无法确认完整性，请检查后重试。";
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                note = Truncate($"应用在任务完成前退出，任务已标记为中断。输出文件检查失败：{exception.Message}", 1800);
            }

            await _jobRepository.SetRecoveryNoteAsync(job.Id, note, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WorkerLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _queue.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (_queue.Reader.TryRead(out var jobId))
                {
                    try
                    {
                        await ProcessJobAsync(jobId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        // A task boundary must not kill the worker loop. The job keeps its
                        // last persisted state and is handled by startup recovery if needed.
                        Debug.WriteLine($"Download worker failed for job {jobId}: {exception}");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal application shutdown.
        }
    }

    private async Task ProcessJobAsync(Guid jobId, CancellationToken workerToken)
    {
        var initial = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
        if (initial is null || initial.Status != DownloadJobStatus.Queued)
        {
            return;
        }

        var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(workerToken);
        if (!_runningJobs.TryAdd(jobId, jobCancellation))
        {
            jobCancellation.Dispose();
            return;
        }

        try
        {
            var startedAt = _timeProvider.GetUtcNow();
            DownloadJob? job;
            JobStep? downloadStep = null;
            await _transitionGate.WaitAsync(workerToken).ConfigureAwait(false);
            try
            {
                job = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
                if (job is null || job.Status != DownloadJobStatus.Queued)
                {
                    return;
                }

                job.Status = DownloadJobStatus.Running;
                job.StartedAtUtc = startedAt;
                job.FinishedAtUtc = null;
                job.ProgressPercent = 0;
                job.EtaText = null;
                job.ErrorSummary = null;
                job.ExitCode = null;
                job.LogPath = _logWriter.GetLogPath(jobId);
                var steps = await _jobRepository.GetStepsAsync(jobId, workerToken).ConfigureAwait(false);
                downloadStep = steps.SingleOrDefault(step => step.StepType == JobStepType.Download);
                if (downloadStep is null)
                {
                    // A Queued job persisted before JobSteps existed gets its factual
                    // first step only when it actually starts executing.
                    downloadStep = CreateDownloadStep(jobId);
                }

                downloadStep.Begin(startedAt, _logWriter.GetStepLogPath(jobId, downloadStep.Id));
                if (!await _jobRepository.UpdateAsync(job, downloadStep, workerToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            finally
            {
                _transitionGate.Release();
            }

            NotifyPlaylistChanged(job.PlaylistId);
            var logPath = job.LogPath!;
            var stepLogPathForRun = downloadStep!.LogPath!;
            var jobToken = jobCancellation.Token;
            YtDlpDownloadResult? result = null;
            string? failure = null;
            Exception? outputLogFailure = null;

            try
            {
                await _logWriter.AppendAsync(
                    logPath,
                    $"Job ID: {job.Id}{Environment.NewLine}" +
                    $"Attempt: {job.AttemptNumber}{Environment.NewLine}" +
                    $"Tool: yt-dlp{Environment.NewLine}" +
                    $"Started: {startedAt:O}{Environment.NewLine}" +
                    $"Step: Download {downloadStep.Id} → {stepLogPathForRun}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);
                await _logWriter.AppendAsync(
                    stepLogPathForRun,
                    $"Job ID: {job.Id}{Environment.NewLine}" +
                    $"Step ID: {downloadStep.Id}{Environment.NewLine}" +
                    $"Step: Download ({downloadStep.StepType}, sequence {downloadStep.Sequence}){Environment.NewLine}" +
                    $"Attempt: {job.AttemptNumber}{Environment.NewLine}" +
                    $"Tool: {downloadStep.ToolName}{Environment.NewLine}" +
                    $"Started: {startedAt:O}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                var context = await _jobRepository.GetContextAsync(jobId, jobToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("任务关联的播放列表或视频已不存在。");
                var validationError = DownloadJobValidation.Validate(context.Job.Options);
                if (validationError is not null)
                {
                    throw new InvalidOperationException(validationError);
                }

                if (string.IsNullOrWhiteSpace(context.Video.Url))
                {
                    throw new InvalidOperationException("视频缺少 URL，无法下载。");
                }

                var workingDirectory = context.Playlist.WorkingDirectory;
                if (string.IsNullOrWhiteSpace(workingDirectory))
                {
                    throw new InvalidOperationException("请先在“编辑播放列表”中配置工作文件夹。");
                }

                if (!Path.IsPathFullyQualified(workingDirectory))
                {
                    throw new InvalidOperationException("播放列表的工作文件夹必须是绝对路径。");
                }

                Directory.CreateDirectory(workingDirectory);
                var settings = await _settingsService.LoadAsync(jobToken).ConfigureAwait(false);
                await _logWriter.AppendAsync(
                    logPath,
                    $"Video ID: {context.Video.ExternalId}{Environment.NewLine}" +
                    $"Working directory: {workingDirectory}{Environment.NewLine}" +
                    $"Options: {DescribeOptions(context.Job.Options)}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);
                await _logWriter.AppendAsync(
                    stepLogPathForRun,
                    $"Video ID: {context.Video.ExternalId}{Environment.NewLine}" +
                    $"Working directory: {workingDirectory}{Environment.NewLine}" +
                    $"Options: {DescribeOptions(context.Job.Options)}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                var request = new YtDlpDownloadRequest(
                    context.Video.Url,
                    context.Video.ExternalId,
                    workingDirectory,
                    context.Job.Options,
                    settings.YtDlpPath);
                var progressChannel = Channel.CreateUnbounded<YtDlpDownloadProgress>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });
                var outputChannel = Channel.CreateUnbounded<ProcessOutputLine>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });

                var pumpTask = PumpProgressAsync(jobId, job.PlaylistId, progressChannel.Reader);
                var outputPumpTask = PumpOutputToLogsAsync(
                    outputChannel.Reader,
                    logPath,
                    stepLogPathForRun);
                try
                {
                    result = await _downloader.DownloadAsync(
                        request,
                        progress => progressChannel.Writer.TryWrite(progress),
                        line => outputChannel.Writer.TryWrite(line),
                        jobToken).ConfigureAwait(false);
                }
                finally
                {
                    progressChannel.Writer.TryComplete();
                    outputChannel.Writer.TryComplete();
                    await pumpTask.ConfigureAwait(false);
                    outputLogFailure = await outputPumpTask.ConfigureAwait(false);
                }

                if (!result.IsSuccess)
                {
                    failure = result.ErrorMessage ?? "yt-dlp 下载失败。";
                }
            }
            catch (OperationCanceledException) when (workerToken.IsCancellationRequested)
            {
                // Application shutdown: leave the persisted Running state for startup recovery.
                throw;
            }
            catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
            {
                // User cancellation is finalized below.
            }
            catch (Exception exception)
            {
                failure = exception.Message;
            }

            if (result is not null)
            {
                await AppendDownloadSummaryAsync(logPath, result).ConfigureAwait(false);
                await AppendDownloadSummaryAsync(stepLogPathForRun, result).ConfigureAwait(false);
            }

            if (outputLogFailure is not null && failure is null)
            {
                failure = $"写入运行日志失败：{outputLogFailure.Message}";
            }

            await _transitionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                var latest = await _jobRepository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false) ?? job;
                var canceled = jobCancellation.IsCancellationRequested ||
                               latest.Status == DownloadJobStatus.CancelRequested;
                latest.FinishedAtUtc = _timeProvider.GetUtcNow();
                latest.ExitCode = result?.ExitCode;
                latest.LogPath = logPath;
                latest.EtaText = null;

                if (canceled)
                {
                    latest.Status = DownloadJobStatus.Cancelled;
                    latest.ProgressPercent = null;
                    latest.ErrorSummary = "用户已取消任务。";
                }
                else if (failure is not null || result is not { IsSuccess: true })
                {
                    latest.Status = DownloadJobStatus.Failed;
                    latest.ProgressPercent = null;
                    latest.ErrorSummary = Truncate(failure ?? result?.ErrorMessage ?? "yt-dlp 下载失败。", 1800);
                }
                else
                {
                    latest.Status = DownloadJobStatus.Completed;
                    latest.ProgressPercent = 100;
                    latest.ErrorSummary = null;
                }

                var expectedStepStatus = latest.Status switch
                {
                    DownloadJobStatus.Completed => JobStepStatus.Succeeded,
                    DownloadJobStatus.Cancelled => JobStepStatus.Cancelled,
                    _ => JobStepStatus.Failed
                };
                try
                {
                    await _logWriter.AppendAsync(
                        logPath,
                        $"Finished: {latest.FinishedAtUtc:O}{Environment.NewLine}" +
                        $"Status: {latest.Status}{Environment.NewLine}" +
                        $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                        (latest.ErrorSummary is null ? string.Empty : $"Error: {latest.ErrorSummary}{Environment.NewLine}"),
                        CancellationToken.None).ConfigureAwait(false);
                    if (downloadStep is not null)
                    {
                        await _logWriter.AppendAsync(
                            stepLogPathForRun,
                            $"Finished: {latest.FinishedAtUtc:O}{Environment.NewLine}" +
                            $"Status: {expectedStepStatus}{Environment.NewLine}" +
                            $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                            (latest.ErrorSummary is null ? string.Empty : $"Error: {latest.ErrorSummary}{Environment.NewLine}"),
                            CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Unable to append job or step footer: {exception}");
                    if (latest.Status == DownloadJobStatus.Completed)
                    {
                        latest.Status = DownloadJobStatus.Failed;
                        latest.ProgressPercent = null;
                        latest.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
                    }
                }

                if (downloadStep is not null)
                {
                    var finalStepStatus = latest.Status switch
                    {
                        DownloadJobStatus.Completed => JobStepStatus.Succeeded,
                        DownloadJobStatus.Cancelled => JobStepStatus.Cancelled,
                        _ => JobStepStatus.Failed
                    };
                    downloadStep.Complete(
                        finalStepStatus,
                        latest.FinishedAtUtc.Value,
                        latest.ExitCode,
                        latest.ErrorSummary);
                }

                await _jobRepository.UpdateAsync(latest, downloadStep, CancellationToken.None).ConfigureAwait(false);
                NotifyPlaylistChanged(latest.PlaylistId);
            }
            finally
            {
                _transitionGate.Release();
            }
        }
        finally
        {
            if (_runningJobs.TryGetValue(jobId, out var registered) &&
                ReferenceEquals(registered, jobCancellation))
            {
                _runningJobs.TryRemove(jobId, out _);
            }

            jobCancellation.Dispose();
        }
    }

    private async Task PumpProgressAsync(
        Guid jobId,
        Guid playlistId,
        ChannelReader<YtDlpDownloadProgress> reader)
    {
        var lastWriteAt = DateTimeOffset.MinValue;
        var highestPercent = 0d;
        try
        {
            await foreach (var progress in reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (progress.Percent < highestPercent)
                {
                    // yt-dlp reports video and audio downloads separately. Do not let
                    // the second stream reset the visible task progress back to 0.
                    continue;
                }

                highestPercent = progress.Percent;
                var now = _timeProvider.GetUtcNow();
                if (progress.Percent < 100 && now - lastWriteAt < ProgressWriteInterval)
                {
                    continue;
                }

                lastWriteAt = now;
                try
                {
                    var saved = await _jobRepository.UpdateProgressAsync(
                        jobId,
                        progress.Percent,
                        progress.EtaText,
                        now).ConfigureAwait(false);
                    if (saved)
                    {
                        NotifyPlaylistChanged(playlistId);
                    }
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Unable to persist download progress for job {jobId}: {exception}");
                }
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Download progress pump stopped for job {jobId}: {exception}");
        }
    }

    private async Task<Exception?> PumpOutputToLogsAsync(
        ChannelReader<ProcessOutputLine> reader,
        string logPath,
        string stepLogPath)
    {
        var batch = new StringBuilder();
        var streamedCharacters = 0;
        var outputLimitReached = false;
        try
        {
            while (await reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                while (reader.TryRead(out var line))
                {
                    if (outputLimitReached)
                    {
                        continue;
                    }

                    var prefix = line.Channel == ProcessOutputChannel.StandardError ? "[stderr] " : "[stdout] ";
                    var formattedLength = prefix.Length + line.Text.Length + Environment.NewLine.Length;
                    if (streamedCharacters + formattedLength > MaxStreamedOutputCharacters)
                    {
                        outputLimitReached = true;
                        batch.AppendLine("[output truncated: streamed log character limit reached]");
                        continue;
                    }

                    batch.Append(prefix);
                    batch.AppendLine(line.Text);
                    streamedCharacters += formattedLength;
                }

                if (batch.Length == 0)
                {
                    continue;
                }

                var text = batch.ToString();
                batch.Clear();
                await _logWriter.AppendAsync(logPath, text, CancellationToken.None).ConfigureAwait(false);
                await _logWriter.AppendAsync(stepLogPath, text, CancellationToken.None).ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to stream process output to logs: {exception}");
            return exception;
        }
    }

    private async Task AppendDownloadSummaryAsync(string logPath, YtDlpDownloadResult result)
    {
        try
        {
            await _logWriter.AppendAsync(
                logPath,
                $"Duration: {result.Duration}{Environment.NewLine}" +
                $"Output files found: {result.OutputFileCount}{Environment.NewLine}").ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to append yt-dlp output to job log {logPath}: {exception}");
        }
    }

    private void NotifyPlaylistChanged(Guid playlistId)
    {
        var handlers = PlaylistChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<Guid>)handler)(playlistId);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Download job change handler failed: {exception}");
            }
        }
    }

    private static DownloadJobOptions CloneOptions(DownloadJobOptions source) => new()
    {
        DownloadVideo = source.DownloadVideo,
        DownloadThumbnail = source.DownloadThumbnail,
        DownloadDescription = source.DownloadDescription,
        IncludeVideoStream = source.IncludeVideoStream,
        VideoCodec = source.VideoCodec,
        VideoQuality = source.VideoQuality,
        IncludeAudioStream = source.IncludeAudioStream,
        AudioCodec = source.AudioCodec,
        AudioQuality = source.AudioQuality,
        VideoFormatId = source.VideoFormatId,
        AudioFormatId = source.AudioFormatId
    };

    private static JobStep CreateDownloadStep(Guid jobId) => new()
    {
        Id = Guid.NewGuid(),
        JobId = jobId,
        StepType = JobStepType.Download,
        Sequence = 0,
        Status = JobStepStatus.Queued,
        ToolName = "yt-dlp"
    };

    private static string DescribeOptions(DownloadJobOptions options) =>
        $"video={options.DownloadVideo}, thumbnail={options.DownloadThumbnail}, " +
        $"description={options.DownloadDescription}, videoStream={options.IncludeVideoStream}, " +
        $"videoFormat={options.VideoFormatId ?? "(legacy selector)"}, " +
        $"audioStream={options.IncludeAudioStream}, audioFormat={options.AudioFormatId ?? "(legacy selector)"}";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
