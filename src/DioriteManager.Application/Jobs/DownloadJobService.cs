using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Subtitles;
using DioriteManager.Application.Transcription;
using DioriteManager.Application.Translation;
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

    Task<DownloadJobCreateResult> CreateTaskAsync(
        Guid playlistId,
        Guid playlistItemId,
        TaskWorkflowOptions options,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> CancelJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> RetryJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<DownloadJobOperationResult> DeleteJobAsync(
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
/// Persists and schedules unified workflow tasks. Download and transcription stages use
/// independent bounded queues/workers, and a successful download hands the same task to
/// its pre-selected transcription step.
/// </summary>
public sealed class DownloadJobService : IDownloadJobService, IAsyncDisposable
{
    private const int DownloadWorkerCount = 2;
    private const int QueueCapacity = 64;
    private const int TranscriptionQueueCapacity = 16;
    private const int TranslationQueueCapacity = 16;
    public const int MaxStreamedOutputCharacters = 2_000_000;
    private static readonly TimeSpan ProgressWriteInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ProgressLogWriteInterval = TimeSpan.FromMilliseconds(500);

    private readonly IJobRepository _jobRepository;
    private readonly IAppSettingsService _settingsService;
    private readonly IYtDlpDownloader _downloader;
    private readonly IFasterWhisperTranscriber? _transcriber;
    private readonly ISubtitleTranslationService? _translationService;
    private readonly IJobLogWriter _logWriter;
    private readonly IJobCompletionNotifier? _completionNotifier;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<Guid> _queue = Channel.CreateBounded<Guid>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = false,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private readonly Channel<Guid> _transcriptionQueue = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(TranscriptionQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
    private readonly Channel<Guid> _translationQueue = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(TranslationQueueCapacity)
        {
            SingleReader = true,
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
        IFasterWhisperTranscriber? transcriber = null,
        TimeProvider? timeProvider = null,
        ISubtitleTranslationService? translationService = null,
        IJobCompletionNotifier? completionNotifier = null)
    {
        _jobRepository = jobRepository;
        _settingsService = settingsService;
        _downloader = downloader;
        _transcriber = transcriber;
        _translationService = translationService;
        _logWriter = logWriter;
        _completionNotifier = completionNotifier;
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

        var workers = Enumerable.Range(0, DownloadWorkerCount)
            .Select(_ => Task.Run(() => WorkerLoopAsync(
                _queue.Reader,
                ProcessJobAsync,
                "Download",
                _shutdown.Token)))
            .ToList();
        if (_transcriber is not null)
        {
            workers.Add(Task.Run(() => WorkerLoopAsync(
                _transcriptionQueue.Reader,
                ProcessTranscriptionJobAsync,
                "Transcription",
                _shutdown.Token)));
        }
        if (_translationService is not null)
        {
            workers.Add(Task.Run(() => WorkerLoopAsync(
                _translationQueue.Reader,
                ProcessTranslationJobAsync,
                "Translation",
                _shutdown.Token)));
        }

        _workers = workers.ToArray();
        var queuedJobs = await _jobRepository.GetQueuedAsync(cancellationToken).ConfigureAwait(false);
        foreach (var queuedJob in queuedJobs)
        {
            var firstStage = (await _jobRepository.GetStepsAsync(queuedJob.Id, cancellationToken)
                    .ConfigureAwait(false))
                .OrderBy(step => step.Sequence)
                .FirstOrDefault(step => step.Status == JobStepStatus.Queued)?
                .StepType;
            if (firstStage is not null)
            {
                await EnqueueStageAsync(queuedJob.Id, firstStage.Value, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<DownloadJobCreateResult> CreateTaskAsync(
        Guid playlistId,
        Guid playlistItemId,
        TaskWorkflowOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var validationError = TaskWorkflowValidation.ValidateForCreation(options);
        if (validationError is not null)
        {
            return DownloadJobCreateResult.Failure(validationError);
        }

        if (options.Transcribe)
        {
            if (_transcriber is null)
            {
                return DownloadJobCreateResult.Failure("当前未启用 faster-whisper 转录。");
            }

            try
            {
                var settings = await _settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
                _ = FasterWhisperExecutable.Resolve(settings.FasterWhisperPath);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                return DownloadJobCreateResult.Failure($"无法启动转录：{exception.Message}");
            }
        }

        Guid? translationProfileId = null;
        string? translationProfileName = null;
        string? translationApiBase = null;
        string? translationModel = null;
        int? translationBatchSize = null;
        int? translationThreadCount = null;
        string? translationTargetLanguage = null;
        string? translationPrompt = null;
        var translationCustomReplacementsEnabled = false;
        var translationSanitizeEnabled = false;
        var translationTraditionalToSimplifiedEnabled = false;
        string? translationCustomReplacements = null;
        if (options.Translation is { } translation)
        {
            if (_translationService is null)
            {
                return DownloadJobCreateResult.Failure("当前未启用 LLM 字幕翻译。");
            }

            try
            {
                var settings = await _settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
                var profile = settings.LlmProfiles.FirstOrDefault(candidate => candidate.Id == translation.ProfileId);
                if (profile is null)
                {
                    return DownloadJobCreateResult.Failure("所选 LLM 配置不存在，请重新选择。");
                }

                var normalizedProfile = LlmProfileValidation.Normalize(profile);
                var profileErrors = LlmProfileValidation.Validate(normalizedProfile);
                if (profileErrors.Count > 0)
                {
                    return DownloadJobCreateResult.Failure(
                        $"所选 LLM 配置无效：{profileErrors.Values.First()}");
                }

                if (LlmTranslationSettingsValidation.ValidateBatchSize(settings.LlmBatchSize) is { } batchSizeError)
                {
                    return DownloadJobCreateResult.Failure($"翻译设置无效：{batchSizeError}");
                }

                if (LlmTranslationSettingsValidation.ValidateThreadCount(settings.LlmThreadCount) is { } threadCountError)
                {
                    return DownloadJobCreateResult.Failure($"翻译设置无效：{threadCountError}");
                }

                _ = VideoCaptionerExecutable.Resolve(settings.VideoCaptionerPath);
                if (string.IsNullOrWhiteSpace(normalizedProfile.ApiKey))
                {
                    return DownloadJobCreateResult.Failure("所选 LLM 配置缺少 API Key，请先在“设置”中保存。");
                }

                var itemContext = await _jobRepository.GetItemContextAsync(playlistItemId, cancellationToken)
                    .ConfigureAwait(false);
                if (itemContext is null || itemContext.Item.PlaylistId != playlistId)
                {
                    return DownloadJobCreateResult.Failure("无法创建任务：播放列表或视频不存在。");
                }

                var targetPath = TranslationFiles.GetChineseSubtitlePath(
                    itemContext.Playlist.SubtitleDirectory,
                    itemContext.Item.Code);
                if (File.Exists(targetPath))
                {
                    return DownloadJobCreateResult.Failure("已存在中文字幕文件，不能创建翻译步骤，也不会覆盖已有字幕。");
                }

                if (!options.Transcribe)
                {
                    var sourcePath = TranscriptionFiles.GetEnglishSubtitlePath(
                        itemContext.Playlist.SubtitleDirectory,
                        itemContext.Item.Code);
                    if (!File.Exists(sourcePath))
                    {
                        return DownloadJobCreateResult.Failure(
                            $"未找到可翻译的英文字幕：{sourcePath}。请同时选择转录，或先准备该文件。");
                    }
                }

                translationProfileId = normalizedProfile.Id;
                translationProfileName = normalizedProfile.Name;
                translationApiBase = normalizedProfile.ApiBase;
                translationModel = normalizedProfile.Model;
                var normalizedRules = TextReplacementRuleValidation.NormalizeAll(settings.TextReplacementRules);
                if (TextReplacementRuleValidation.ValidateRuleSet(normalizedRules) is { } rulesError)
                {
                    return DownloadJobCreateResult.Failure($"翻译设置无效：{rulesError}");
                }

                var postProcessing = translation.EffectivePostProcessing;
                translationBatchSize = settings.LlmBatchSize;
                translationThreadCount = settings.LlmThreadCount;
                translationTargetLanguage = TranslationJobValidation.DefaultTargetLanguage;
                translationPrompt = string.IsNullOrWhiteSpace(itemContext.Playlist.TranslationPromptTemplate)
                    ? null
                    : itemContext.Playlist.TranslationPromptTemplate;
                translationCustomReplacementsEnabled = postProcessing.ApplyCustomReplacements;
                translationSanitizeEnabled = postProcessing.ApplySanitize;
                translationTraditionalToSimplifiedEnabled = postProcessing.ConvertTraditionalToSimplified;
                translationCustomReplacements = TextReplacementSnapshot.Serialize(normalizedRules);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                return DownloadJobCreateResult.Failure($"无法创建翻译任务：{exception.Message}");
            }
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
            Options = CloneOptions(options.Download),
            TranscriptionVadFilter = options.Transcription.VadFilter,
            TranscriptionUseBatched = options.Transcription.UseBatched,
            TranscriptionModel = options.Transcription.Model.Trim(),
            TranscriptionLanguage = options.Transcription.Language.Trim(),
            TranslationProfileId = translationProfileId,
            TranslationProfileName = translationProfileName,
            TranslationApiBase = translationApiBase,
            TranslationModel = translationModel,
            TranslationBatchSize = translationBatchSize,
            TranslationThreadCount = translationThreadCount,
            TranslationTargetLanguage = translationTargetLanguage,
            TranslationPrompt = translationPrompt,
            TranslationCustomReplacementsEnabled = translationCustomReplacementsEnabled,
            TranslationSanitizeEnabled = translationSanitizeEnabled,
            TranslationTraditionalToSimplifiedEnabled = translationTraditionalToSimplifiedEnabled,
            TranslationCustomReplacements = translationCustomReplacements,
            Status = DownloadJobStatus.Queued,
            CreatedAtUtc = _timeProvider.GetUtcNow()
        };
        var steps = CreateWorkflowSteps(job.Id, options);
        if (!await _jobRepository.AddAsync(job, steps, cancellationToken).ConfigureAwait(false))
        {
            return DownloadJobCreateResult.Failure("无法创建任务：视频不存在，或该视频已有进行中的任务。");
        }

        NotifyPlaylistChanged(job.PlaylistId);
        await EnqueueStageAsync(job.Id, steps[0].StepType, cancellationToken).ConfigureAwait(false);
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
                job.VideoProgressPercent = null;
                job.AudioProgressPercent = null;
                job.EtaText = null;
                job.ErrorSummary = "用户已取消任务。";
                var steps = (await _jobRepository.GetStepsAsync(jobId, cancellationToken).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                foreach (var step in steps.Where(step => step.Status is JobStepStatus.Queued or JobStepStatus.Running))
                {
                    step.Complete(
                        JobStepStatus.Cancelled,
                        job.FinishedAtUtc.Value,
                        step.ExitCode,
                        job.ErrorSummary);
                }

                await _jobRepository.UpdateAsync(job, steps, cancellationToken).ConfigureAwait(false);
                NotifyPlaylistChanged(job.PlaylistId);
                return DownloadJobOperationResult.Success(jobId, job.AttemptNumber);
            }

            if (job.Status == DownloadJobStatus.Running)
            {
                if (!_runningJobs.TryGetValue(jobId, out var cancellation))
                {
                    // The task is between stages and waiting in the next stage's channel.
                    // No tool is active, so finish cancellation immediately.
                    var finishedAt = _timeProvider.GetUtcNow();
                    job.Status = DownloadJobStatus.Cancelled;
                    job.FinishedAtUtc = finishedAt;
                    job.ProgressPercent = null;
                    job.VideoProgressPercent = null;
                    job.AudioProgressPercent = null;
                    job.EtaText = null;
                    job.ErrorSummary = "用户已取消任务。";
                    var steps = (await _jobRepository.GetStepsAsync(jobId, cancellationToken).ConfigureAwait(false))
                        .OrderBy(step => step.Sequence)
                        .ToList();
                    foreach (var step in steps.Where(step => step.Status is JobStepStatus.Queued or JobStepStatus.Running))
                    {
                        if (step.Status == JobStepStatus.Running)
                        {
                            step.Complete(JobStepStatus.Cancelled, finishedAt, step.ExitCode, job.ErrorSummary);
                        }
                        else
                        {
                            step.Skip(finishedAt, "任务已取消，未执行。");
                        }
                    }

                    await _jobRepository.UpdateAsync(job, steps, cancellationToken).ConfigureAwait(false);
                    NotifyPlaylistChanged(job.PlaylistId);
                    return DownloadJobOperationResult.Success(jobId, job.AttemptNumber);
                }

                job.Status = DownloadJobStatus.CancelRequested;
                job.EtaText = null;
                await _jobRepository.UpdateAsync(job, cancellationToken: cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The worker finished between the status check and the cancel signal.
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

            var retryStages = (await _jobRepository.GetStepsAsync(jobId, cancellationToken).ConfigureAwait(false))
                .OrderBy(step => step.Sequence)
                .Select(step => step.StepType)
                .ToList();
            if (retryStages.Count == 0)
            {
                return DownloadJobOperationResult.Failure("原任务没有可重试的步骤。");
            }

            if (retryStages.Contains(JobStepType.Transcribe) && _transcriber is null)
            {
                return DownloadJobOperationResult.Failure("当前未启用 faster-whisper 转录。");
            }

            if (retryStages.Contains(JobStepType.Translate))
            {
                if (_translationService is null)
                {
                    return DownloadJobOperationResult.Failure("当前未启用 LLM 字幕翻译。");
                }

                try
                {
                    if (ValidateTranslationSnapshot(original) is { } snapshotError)
                    {
                        return DownloadJobOperationResult.Failure(snapshotError);
                    }

                    var settings = await _settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
                    _ = VideoCaptionerExecutable.Resolve(settings.VideoCaptionerPath);
                    var profile = settings.LlmProfiles.FirstOrDefault(candidate =>
                        candidate.Id == original.TranslationProfileId!.Value);
                    if (string.IsNullOrWhiteSpace(profile?.ApiKey))
                    {
                        return DownloadJobOperationResult.Failure(
                            "原翻译任务使用的 API Key 已不存在，请重新配置后再创建任务。");
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    return DownloadJobOperationResult.Failure($"无法重试翻译任务：{exception.Message}");
                }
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
                TranscriptionVadFilter = original.TranscriptionVadFilter,
                TranscriptionUseBatched = original.TranscriptionUseBatched,
                TranscriptionModel = original.TranscriptionModel,
                TranscriptionLanguage = original.TranscriptionLanguage,
                TranslationProfileId = original.TranslationProfileId,
                TranslationProfileName = original.TranslationProfileName,
                TranslationApiBase = original.TranslationApiBase,
                TranslationModel = original.TranslationModel,
                TranslationBatchSize = original.TranslationBatchSize,
                TranslationThreadCount = original.TranslationThreadCount,
                TranslationTargetLanguage = original.TranslationTargetLanguage,
                TranslationPrompt = original.TranslationPrompt,
                TranslationCustomReplacementsEnabled = original.TranslationCustomReplacementsEnabled,
                TranslationSanitizeEnabled = original.TranslationSanitizeEnabled,
                TranslationTraditionalToSimplifiedEnabled = original.TranslationTraditionalToSimplifiedEnabled,
                TranslationCustomReplacements = original.TranslationCustomReplacements,
                Status = DownloadJobStatus.Queued,
                AttemptNumber = nextAttempt,
                RetryOfJobId = original.Id,
                CreatedAtUtc = _timeProvider.GetUtcNow()
            };

            var retrySteps = retryStages
                .Select((stage, sequence) => CreateStep(retry.Id, stage, sequence))
                .ToList();
            if (!await _jobRepository.AddAsync(retry, retrySteps, cancellationToken).ConfigureAwait(false))
            {
                return DownloadJobOperationResult.Failure("无法重试任务：视频不存在或已有进行中的任务。");
            }

            NotifyPlaylistChanged(retry.PlaylistId);
            await EnqueueStageAsync(retry.Id, retryStages[0], cancellationToken).ConfigureAwait(false);
            return DownloadJobOperationResult.Success(retry.Id, retry.AttemptNumber);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task<DownloadJobOperationResult> DeleteJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await _transitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var job = await _jobRepository.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return DownloadJobOperationResult.Failure("未找到要删除的任务。");
            }

            if (job.Status is DownloadJobStatus.Pending or DownloadJobStatus.Queued or
                DownloadJobStatus.Running or DownloadJobStatus.CancelRequested)
            {
                return DownloadJobOperationResult.Failure("只能删除已经结束的任务。");
            }

            // Delete logs first so a locked or otherwise undeletable log keeps the
            // database record visible; the user can close the viewer and retry.
            var logDeletion = await _logWriter.DeleteJobLogsAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (!logDeletion.IsSuccess)
            {
                return DownloadJobOperationResult.Failure(
                    $"{logDeletion.ErrorMessage ?? "无法删除任务日志。"} 任务记录已保留，请关闭占用日志的程序后重试。");
            }

            try
            {
                return await _jobRepository.DeleteAsync(jobId, cancellationToken).ConfigureAwait(false)
                    ? DownloadJobOperationResult.Success(jobId, job.AttemptNumber)
                    : DownloadJobOperationResult.Failure("删除任务记录失败：记录已不存在或状态已变化。日志文件已删除。");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return DownloadJobOperationResult.Failure(
                    $"日志文件已删除，但删除任务记录失败：{exception.Message}");
            }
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
        _transcriptionQueue.Writer.TryComplete();
        _translationQueue.Writer.TryComplete();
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
            var steps = (await _jobRepository.GetStepsAsync(job.Id, cancellationToken).ConfigureAwait(false))
                .OrderBy(step => step.Sequence)
                .ToList();
            var unfinishedStep = steps.FirstOrDefault(step => step.Status is
                JobStepStatus.Interrupted or JobStepStatus.Skipped or JobStepStatus.Running);
            if (unfinishedStep?.StepType is JobStepType.Transcribe or JobStepType.Translate)
            {
                var stageName = unfinishedStep.StepType == JobStepType.Translate ? "翻译" : "转录";
                note = unfinishedStep.Status == JobStepStatus.Skipped
                    ? $"应用在任务完成前退出，{stageName}步骤尚未开始，任务已标记为中断。请重试。"
                    : $"应用在任务完成前退出，{stageName}步骤已标记为中断。未确认字幕是否完整，请检查目标字幕或重试。";
                await _jobRepository.SetRecoveryNoteAsync(job.Id, note, cancellationToken).ConfigureAwait(false);
                continue;
            }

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
                    var inspection = DownloadOutputInspector.Inspect(
                        directory,
                        context.Video.Title,
                        context.Video.ExternalId);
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

    private async Task WorkerLoopAsync(
        ChannelReader<Guid> reader,
        Func<Guid, CancellationToken, Task> processor,
        string workerName,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var jobId))
                {
                    try
                    {
                        await processor(jobId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        // A task boundary must not kill the worker loop. The job keeps its
                        // last persisted state and is handled by startup recovery if needed.
                        Debug.WriteLine($"{workerName} worker failed for job {jobId}: {exception}");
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

        JobStepType? nextStage = null;
        try
        {
            var startedAt = _timeProvider.GetUtcNow();
            DownloadJob? job;
            JobStep? downloadStep = null;
            await _transitionGate.WaitAsync(workerToken).ConfigureAwait(false);
            try
            {
                job = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
                if (job is null)
                {
                    return;
                }

                if (job.Status == DownloadJobStatus.CancelRequested)
                {
                    await CancelWaitingWorkflowAsync(job, workerToken).ConfigureAwait(false);
                    return;
                }

                if (job.Status != DownloadJobStatus.Queued)
                {
                    return;
                }

                var steps = (await _jobRepository.GetStepsAsync(jobId, workerToken).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                var firstQueued = steps.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
                if (firstQueued?.StepType != JobStepType.Download ||
                    steps.Any(step => step.Status == JobStepStatus.Running))
                {
                    return;
                }

                downloadStep = firstQueued;

                job.Status = DownloadJobStatus.Running;
                job.StartedAtUtc = startedAt;
                job.FinishedAtUtc = null;
                job.ProgressPercent = 0;
                job.VideoProgressPercent = null;
                job.AudioProgressPercent = null;
                job.EtaText = null;
                job.ErrorSummary = null;
                job.ExitCode = null;
                job.LogPath = _logWriter.GetLogPath(jobId);

                downloadStep.Begin(startedAt);
                if (!await _jobRepository.UpdateAsync(job, steps, workerToken).ConfigureAwait(false))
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
                    $"Stage: Download{Environment.NewLine}",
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

                var request = new YtDlpDownloadRequest(
                    context.Video.Url,
                    context.Video.ExternalId,
                    context.Video.Title,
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
                    logPath);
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
            }

            if (outputLogFailure is not null && failure is null)
            {
                failure = $"写入运行日志失败：{outputLogFailure.Message}";
            }

            DownloadJob? finishedJob = null;
            IReadOnlyList<JobStep>? finishedSteps = null;
            await _transitionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                var latest = await _jobRepository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false) ?? job;
                var canceled = jobCancellation.IsCancellationRequested ||
                               latest.Status == DownloadJobStatus.CancelRequested;
                var finishedAt = _timeProvider.GetUtcNow();
                var allSteps = (await _jobRepository.GetStepsAsync(jobId, CancellationToken.None).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                downloadStep = allSteps.FirstOrDefault(step => step.Id == downloadStep!.Id) ?? downloadStep;
                if (downloadStep is not null && !allSteps.Contains(downloadStep))
                {
                    allSteps.Add(downloadStep);
                }

                latest.FinishedAtUtc = finishedAt;
                latest.ExitCode = result?.ExitCode;
                latest.LogPath = logPath;
                latest.EtaText = null;

                if (canceled)
                {
                    latest.Status = DownloadJobStatus.Cancelled;
                    latest.ProgressPercent = null;
                    latest.VideoProgressPercent = null;
                    latest.AudioProgressPercent = null;
                    latest.ErrorSummary = "用户已取消任务。";
                }
                else if (failure is not null || result is not { IsSuccess: true })
                {
                    latest.Status = DownloadJobStatus.Failed;
                    latest.ProgressPercent = null;
                    latest.VideoProgressPercent = null;
                    latest.AudioProgressPercent = null;
                    latest.ErrorSummary = Truncate(failure ?? result?.ErrorMessage ?? "yt-dlp 下载失败。", 1800);
                }
                else
                {
                    latest.Status = DownloadJobStatus.Completed;
                    latest.ProgressPercent = 100;
                    latest.VideoProgressPercent = null;
                    latest.AudioProgressPercent = null;
                    latest.ErrorSummary = null;
                }

                var advanced = false;
                if (latest.Status == DownloadJobStatus.Completed &&
                    downloadStep is not null)
                {
                    var following = allSteps.FirstOrDefault(step =>
                        step.Sequence > downloadStep.Sequence && step.Status == JobStepStatus.Queued);
                    if (following?.StepType is JobStepType.Transcribe or JobStepType.Translate)
                    {
                        var nextStageName = following.StepType.ToString();
                        try
                        {
                            await _logWriter.AppendAsync(
                                logPath,
                                $"Stage completed: Download{Environment.NewLine}" +
                                $"Completed: {finishedAt:O}{Environment.NewLine}" +
                                $"Status: Succeeded{Environment.NewLine}" +
                                $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                                $"Next step: {nextStageName}{Environment.NewLine}",
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception exception)
                        {
                            Debug.WriteLine($"Unable to append download stage footer: {exception}");
                            latest.Status = DownloadJobStatus.Failed;
                            latest.ProgressPercent = null;
                            latest.VideoProgressPercent = null;
                            latest.AudioProgressPercent = null;
                            latest.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
                            failure = latest.ErrorSummary;
                        }

                        if (latest.Status == DownloadJobStatus.Completed)
                        {
                            latest.Status = DownloadJobStatus.Running;
                            latest.ProgressPercent = null;
                            latest.VideoProgressPercent = null;
                            latest.AudioProgressPercent = null;
                            latest.EtaText = null;
                            latest.ErrorSummary = null;
                            latest.FinishedAtUtc = null;
                            downloadStep.Complete(JobStepStatus.Succeeded, finishedAt, latest.ExitCode, null);
                            await _jobRepository.UpdateAsync(latest, allSteps, CancellationToken.None).ConfigureAwait(false);
                            NotifyPlaylistChanged(latest.PlaylistId);
                            nextStage = following.StepType;
                            advanced = true;
                        }
                    }
                }

                if (!advanced)
                {
                    try
                    {
                        await _logWriter.AppendAsync(
                            logPath,
                            $"Finished: {latest.FinishedAtUtc:O}{Environment.NewLine}" +
                            $"Status: {latest.Status}{Environment.NewLine}" +
                            $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                            (latest.ErrorSummary is null ? string.Empty : $"Error: {latest.ErrorSummary}{Environment.NewLine}"),
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"Unable to append job footer: {exception}");
                        if (latest.Status == DownloadJobStatus.Completed)
                        {
                            latest.Status = DownloadJobStatus.Failed;
                            latest.ProgressPercent = null;
                            latest.VideoProgressPercent = null;
                            latest.AudioProgressPercent = null;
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
                            finishedAt,
                            latest.ExitCode,
                            latest.ErrorSummary);
                    }

                    foreach (var remaining in allSteps.Where(step =>
                                 step.Id != downloadStep?.Id && step.Status == JobStepStatus.Queued))
                    {
                        remaining.Skip(
                            finishedAt,
                            latest.Status == DownloadJobStatus.Cancelled
                                ? "任务已取消，未执行。"
                                : "前序下载步骤未成功，未执行。");
                    }

                    await _jobRepository.UpdateAsync(latest, allSteps, CancellationToken.None).ConfigureAwait(false);
                    NotifyPlaylistChanged(latest.PlaylistId);
                    finishedJob = latest;
                    finishedSteps = allSteps;
                }
            }
            finally
            {
                _transitionGate.Release();
            }

            if (finishedJob is not null && finishedSteps is not null)
            {
                await NotifyJobFinishedAsync(finishedJob, finishedSteps).ConfigureAwait(false);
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

        if (nextStage is { } stage)
        {
            await EnqueueStageAsync(jobId, stage, workerToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessTranscriptionJobAsync(Guid jobId, CancellationToken workerToken)
    {
        var transcriber = _transcriber;
        var initial = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
        if (initial is null || transcriber is null ||
            initial.Status is not (DownloadJobStatus.Queued or DownloadJobStatus.Running or DownloadJobStatus.CancelRequested))
        {
            return;
        }

        var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(workerToken);
        if (!_runningJobs.TryAdd(jobId, jobCancellation))
        {
            jobCancellation.Dispose();
            return;
        }

        JobStepType? nextStage = null;
        try
        {
            var startedAt = _timeProvider.GetUtcNow();
            DownloadJob? job;
            JobStep? transcriptionStep = null;
            await _transitionGate.WaitAsync(workerToken).ConfigureAwait(false);
            try
            {
                job = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
                if (job is null)
                {
                    return;
                }

                if (job.Status == DownloadJobStatus.CancelRequested)
                {
                    await CancelWaitingWorkflowAsync(job, workerToken).ConfigureAwait(false);
                    return;
                }

                var steps = (await _jobRepository.GetStepsAsync(jobId, workerToken).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                if (job.Status is not (DownloadJobStatus.Queued or DownloadJobStatus.Running) ||
                    steps.Any(step => step.Status == JobStepStatus.Running))
                {
                    return;
                }

                transcriptionStep = steps.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
                if (transcriptionStep?.StepType != JobStepType.Transcribe)
                {
                    return;
                }

                if (transcriptionStep is null)
                {
                    return;
                }

                job.Status = DownloadJobStatus.Running;
                if (job.StartedAtUtc is null)
                {
                    job.StartedAtUtc = startedAt;
                }

                job.FinishedAtUtc = null;
                job.ProgressPercent = null;
                job.VideoProgressPercent = null;
                job.AudioProgressPercent = null;
                job.EtaText = null;
                job.ErrorSummary = null;
                job.ExitCode = null;
                job.TranscriptionOutputPath = null;
                job.LogPath ??= _logWriter.GetLogPath(jobId);
                transcriptionStep.Begin(startedAt);
                if (!await _jobRepository.UpdateAsync(job, steps, workerToken).ConfigureAwait(false))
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
            var jobToken = jobCancellation.Token;
            FasterWhisperTranscriptionResult? result = null;
            SrtNormalizationResult? normalization = null;
            string? failure = null;
            string? targetPath = null;
            var skippedExistingSubtitle = false;
            Exception? outputLogFailure = null;

            try
            {
                await _logWriter.AppendAsync(
                    logPath,
                    $"Job ID: {job.Id}{Environment.NewLine}" +
                    $"Attempt: {job.AttemptNumber}{Environment.NewLine}" +
                    $"Tool: faster-whisper-xxl{Environment.NewLine}" +
                    $"Started: {startedAt:O}{Environment.NewLine}" +
                    $"Stage: Transcribe{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                var context = await _jobRepository.GetContextAsync(jobId, jobToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("任务关联的播放列表或视频已不存在。");
                var sourceVideo = TranscriptionFiles.FindSourceVideo(
                    context.Playlist.WorkingDirectory,
                    context.Video.Title,
                    context.Video.ExternalId)
                    ?? throw new InvalidOperationException(
                        "未找到可转录的本地媒体文件。请先完成视频下载，并确认工作文件夹中保留了视频或音频文件。");
                targetPath = TranscriptionFiles.GetEnglishSubtitlePath(
                    context.Playlist.SubtitleDirectory,
                    context.Item.Code);
                await _logWriter.AppendAsync(
                    logPath,
                    $"Video ID: {context.Video.ExternalId}{Environment.NewLine}" +
                    $"Source media: {sourceVideo}{Environment.NewLine}" +
                    $"Subtitle output: {targetPath}{Environment.NewLine}" +
                    $"Options: {DescribeTranscriptionOptions(context.Job)}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                if (File.Exists(targetPath))
                {
                    skippedExistingSubtitle = true;
                    await _logWriter.AppendAsync(
                        logPath,
                        $"Existing subtitle found: {targetPath}{Environment.NewLine}" +
                        $"Transcript skipped.{Environment.NewLine}",
                        jobToken).ConfigureAwait(false);
                }
                else
                {
                    var settings = await _settingsService.LoadAsync(jobToken).ConfigureAwait(false);
                    var stagingDirectory = TranscriptionFiles.CreateStagingDirectory(job.Id);
                    try
                    {
                        var request = new FasterWhisperTranscriptionRequest(
                            sourceVideo,
                            stagingDirectory,
                            settings.FasterWhisperPath,
                            context.Job.TranscriptionVadFilter,
                            context.Job.TranscriptionUseBatched,
                            context.Job.TranscriptionModel,
                            context.Job.TranscriptionLanguage);
                        var outputChannel = Channel.CreateUnbounded<ProcessOutputLine>(
                            new UnboundedChannelOptions
                            {
                                SingleReader = true,
                                SingleWriter = false,
                                AllowSynchronousContinuations = false
                            });
                        var progressChannel = Channel.CreateUnbounded<FasterWhisperTranscriptionProgress>(
                            new UnboundedChannelOptions
                            {
                                SingleReader = true,
                                SingleWriter = false,
                                AllowSynchronousContinuations = false
                            });
                        var outputPumpTask = PumpOutputToLogsAsync(
                            outputChannel.Reader,
                            logPath);
                        var progressPumpTask = PumpTranscriptionProgressAsync(
                            job.Id,
                            job.PlaylistId,
                            progressChannel.Reader);
                        try
                        {
                            result = await transcriber.TranscribeAsync(
                                request,
                                line =>
                                {
                                    outputChannel.Writer.TryWrite(line);
                                    if (FasterWhisperProgressParser.TryParse(line.Text, out var progress))
                                    {
                                        progressChannel.Writer.TryWrite(progress);
                                    }
                                },
                                jobToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            outputChannel.Writer.TryComplete();
                            progressChannel.Writer.TryComplete();
                            outputLogFailure = await outputPumpTask.ConfigureAwait(false);
                            await progressPumpTask.ConfigureAwait(false);
                        }

                        if (!result.IsSuccess)
                        {
                            failure = result.ErrorMessage ?? "faster-whisper 转录失败。";
                        }
                        else if (string.IsNullOrWhiteSpace(result.OutputPath) || !File.Exists(result.OutputPath))
                        {
                            failure = "faster-whisper 报告成功，但未找到生成的 SRT 文件。";
                        }
                        else
                        {
                            var srtText = await File.ReadAllTextAsync(result.OutputPath, jobToken).ConfigureAwait(false);
                            normalization = SrtParser.NormalizeZeroDurationCues(srtText);
                            if (!string.Equals(normalization.Content, srtText, StringComparison.Ordinal))
                            {
                                await File.WriteAllTextAsync(
                                    result.OutputPath,
                                    normalization.Content,
                                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                                    jobToken).ConfigureAwait(false);
                            }

                            _ = SrtParser.Parse(normalization.Content);
                            if (File.Exists(targetPath))
                            {
                                failure = "目标英文字幕文件在转录期间出现，未覆盖已有文件。";
                            }
                            else
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                                File.Move(result.OutputPath, targetPath, overwrite: false);
                            }
                        }
                    }
                    finally
                    {
                        TranscriptionFiles.TryDeleteStagingDirectory(job.Id);
                    }
                }

                if (result is not null)
                {
                    await AppendTranscriptionSummaryAsync(logPath, result).ConfigureAwait(false);
                }

                if (normalization?.Adjustments is { Count: > 0 } adjustments)
                {
                    await AppendTranscriptionTimelineAsync(logPath, adjustments).ConfigureAwait(false);
                }

                if (outputLogFailure is not null && failure is null)
                {
                    failure = $"写入运行日志失败：{outputLogFailure.Message}";
                }
            }
            catch (OperationCanceledException) when (workerToken.IsCancellationRequested)
            {
                // Application shutdown: leave Running / CancelRequested for startup recovery.
                throw;
            }
            catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
            {
                // User cancellation is finalized below.
            }
            catch (InvalidDataException exception)
            {
                failure = $"转录生成的 SRT 格式无效：{exception.Message}";
            }
            catch (Exception exception)
            {
                failure = exception.Message;
            }

            DownloadJob? finishedJob = null;
            IReadOnlyList<JobStep>? finishedSteps = null;
            await _transitionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                var latest = await _jobRepository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false) ?? job;
                var canceled = jobCancellation.IsCancellationRequested ||
                               latest.Status == DownloadJobStatus.CancelRequested;
                var finishedAt = _timeProvider.GetUtcNow();
                var allSteps = (await _jobRepository.GetStepsAsync(jobId, CancellationToken.None).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                transcriptionStep = allSteps.FirstOrDefault(step => step.Id == transcriptionStep!.Id) ?? transcriptionStep;
                if (transcriptionStep is not null && !allSteps.Contains(transcriptionStep))
                {
                    allSteps.Add(transcriptionStep);
                }

                latest.FinishedAtUtc = finishedAt;
                latest.EtaText = null;
                latest.ProgressPercent = null;
                latest.VideoProgressPercent = null;
                latest.AudioProgressPercent = null;
                latest.LogPath = logPath;
                latest.ExitCode = skippedExistingSubtitle ? 0 : result?.ExitCode;
                latest.TranscriptionOutputPath = failure is null && targetPath is not null ? targetPath : null;

                if (canceled)
                {
                    latest.Status = DownloadJobStatus.Cancelled;
                    latest.ErrorSummary = "用户已取消任务。";
                }
                else if (failure is not null || (!skippedExistingSubtitle && result is not { IsSuccess: true }))
                {
                    latest.Status = DownloadJobStatus.Failed;
                    latest.ErrorSummary = Truncate(
                        failure ?? result?.ErrorMessage ?? "faster-whisper 转录失败。",
                        1800);
                }
                else
                {
                    latest.Status = DownloadJobStatus.Completed;
                    latest.ErrorSummary = null;
                }

                var warning = latest.Status == DownloadJobStatus.Completed
                    ? result?.WarningMessage
                    : null;
                var finalStepStatus = latest.Status switch
                {
                    DownloadJobStatus.Completed when warning is not null => JobStepStatus.SucceededWithWarning,
                    DownloadJobStatus.Completed => JobStepStatus.Succeeded,
                    DownloadJobStatus.Cancelled => JobStepStatus.Cancelled,
                    _ => JobStepStatus.Failed
                };
                var following = transcriptionStep is null
                    ? null
                    : allSteps.FirstOrDefault(step =>
                        step.Sequence > transcriptionStep.Sequence && step.Status == JobStepStatus.Queued);
                var advanced = false;
                if (latest.Status == DownloadJobStatus.Completed &&
                    following?.StepType == JobStepType.Translate &&
                    transcriptionStep is not null)
                {
                    try
                    {
                        await _logWriter.AppendAsync(
                            logPath,
                            $"Stage completed: Transcribe{Environment.NewLine}" +
                            $"Completed: {finishedAt:O}{Environment.NewLine}" +
                            $"Status: Succeeded{Environment.NewLine}" +
                            $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                            $"Next step: Translate{Environment.NewLine}",
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"Unable to append transcription stage footer: {exception}");
                        latest.Status = DownloadJobStatus.Failed;
                        latest.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
                        finalStepStatus = JobStepStatus.Failed;
                    }

                    if (latest.Status == DownloadJobStatus.Completed)
                    {
                        latest.Status = DownloadJobStatus.Running;
                        latest.FinishedAtUtc = null;
                        latest.ErrorSummary = null;
                        transcriptionStep.Complete(
                            finalStepStatus,
                            finishedAt,
                            latest.ExitCode,
                            warning);
                        await _jobRepository.UpdateAsync(latest, allSteps, CancellationToken.None).ConfigureAwait(false);
                        NotifyPlaylistChanged(latest.PlaylistId);
                        nextStage = JobStepType.Translate;
                        advanced = true;
                    }
                }

                if (!advanced)
                {
                    try
                    {
                        await _logWriter.AppendAsync(
                            logPath,
                            $"Finished: {latest.FinishedAtUtc:O}{Environment.NewLine}" +
                            $"Status: {latest.Status}{Environment.NewLine}" +
                            $"Exit code: {latest.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                            (latest.TranscriptionOutputPath is null ? string.Empty : $"Subtitle: {latest.TranscriptionOutputPath}{Environment.NewLine}") +
                            (warning is null ? string.Empty : $"Warning: {warning}{Environment.NewLine}") +
                            (latest.ErrorSummary is null ? string.Empty : $"Error: {latest.ErrorSummary}{Environment.NewLine}"),
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        Debug.WriteLine($"Unable to append transcription footer: {exception}");
                        if (latest.Status == DownloadJobStatus.Completed)
                        {
                            latest.Status = DownloadJobStatus.Failed;
                            latest.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
                            finalStepStatus = JobStepStatus.Failed;
                        }
                    }

                    if (transcriptionStep is not null)
                    {
                        transcriptionStep.Complete(
                            finalStepStatus,
                            finishedAt,
                            latest.ExitCode,
                            failure ?? latest.ErrorSummary ?? warning);
                    }

                    foreach (var remaining in allSteps.Where(step =>
                                 step.Id != transcriptionStep?.Id && step.Status == JobStepStatus.Queued))
                    {
                        remaining.Skip(
                            finishedAt,
                            latest.Status == DownloadJobStatus.Cancelled
                                ? "任务已取消，未执行。"
                                : "前序转录步骤未成功，未执行。");
                    }

                    await _jobRepository.UpdateAsync(latest, allSteps, CancellationToken.None).ConfigureAwait(false);
                    NotifyPlaylistChanged(latest.PlaylistId);
                    finishedJob = latest;
                    finishedSteps = allSteps;
                }
            }
            finally
            {
                _transitionGate.Release();
            }

            if (finishedJob is not null && finishedSteps is not null)
            {
                await NotifyJobFinishedAsync(finishedJob, finishedSteps).ConfigureAwait(false);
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

        if (nextStage is { } stage)
        {
            await EnqueueStageAsync(jobId, stage, workerToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessTranslationJobAsync(Guid jobId, CancellationToken workerToken)
    {
        var translationService = _translationService;
        var initial = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
        if (initial is null || translationService is null ||
            initial.Status is not (DownloadJobStatus.Queued or DownloadJobStatus.Running or DownloadJobStatus.CancelRequested))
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
            JobStep? translationStep = null;
            await _transitionGate.WaitAsync(workerToken).ConfigureAwait(false);
            try
            {
                job = await _jobRepository.GetAsync(jobId, workerToken).ConfigureAwait(false);
                if (job is null)
                {
                    return;
                }

                if (job.Status == DownloadJobStatus.CancelRequested)
                {
                    await CancelWaitingWorkflowAsync(job, workerToken).ConfigureAwait(false);
                    return;
                }

                var steps = (await _jobRepository.GetStepsAsync(jobId, workerToken).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                if (job.Status is not (DownloadJobStatus.Queued or DownloadJobStatus.Running) ||
                    steps.Any(step => step.Status == JobStepStatus.Running))
                {
                    return;
                }

                translationStep = steps.FirstOrDefault(step => step.Status == JobStepStatus.Queued);
                if (translationStep?.StepType != JobStepType.Translate)
                {
                    return;
                }

                job.Status = DownloadJobStatus.Running;
                if (job.StartedAtUtc is null)
                {
                    job.StartedAtUtc = startedAt;
                }

                job.FinishedAtUtc = null;
                job.ProgressPercent = null;
                job.VideoProgressPercent = null;
                job.AudioProgressPercent = null;
                job.EtaText = null;
                job.ErrorSummary = null;
                job.ExitCode = null;
                job.TranslationOutputPath = null;
                job.LogPath ??= _logWriter.GetLogPath(jobId);
                translationStep.Begin(startedAt);
                if (!await _jobRepository.UpdateAsync(job, steps, workerToken).ConfigureAwait(false))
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
            var jobToken = jobCancellation.Token;
            SubtitleTranslationResult? result = null;
            string? failure = null;
            string? warning = null;
            string? targetPath = null;
            string? apiKey = null;
            var skippedExistingSubtitle = false;
            Exception? outputLogFailure = null;

            try
            {
                await _logWriter.AppendAsync(
                    logPath,
                    $"Job ID: {job.Id}{Environment.NewLine}" +
                    $"Attempt: {job.AttemptNumber}{Environment.NewLine}" +
                    $"Tool: VideoCaptioner{Environment.NewLine}" +
                    $"Started: {startedAt:O}{Environment.NewLine}" +
                    $"Stage: Translate{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                var context = await _jobRepository.GetContextAsync(jobId, jobToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("任务关联的播放列表或视频已不存在。");
                var sourcePath = TranscriptionFiles.GetEnglishSubtitlePath(
                    context.Playlist.SubtitleDirectory,
                    context.Item.Code);
                targetPath = TranslationFiles.GetChineseSubtitlePath(
                    context.Playlist.SubtitleDirectory,
                    context.Item.Code);
                await _logWriter.AppendAsync(
                    logPath,
                    $"Video ID: {context.Video.ExternalId}{Environment.NewLine}" +
                    $"Source subtitle: {sourcePath}{Environment.NewLine}" +
                    $"Subtitle output: {targetPath}{Environment.NewLine}" +
                    $"Options: {DescribeTranslationOptions(job)}{Environment.NewLine}",
                    jobToken).ConfigureAwait(false);

                if (File.Exists(targetPath))
                {
                    skippedExistingSubtitle = true;
                    warning = "已存在中文字幕，未执行翻译。";
                    await _logWriter.AppendAsync(
                        logPath,
                        $"Existing subtitle found: {targetPath}{Environment.NewLine}" +
                        "Translation skipped; existing subtitle was not overwritten." + Environment.NewLine,
                        jobToken).ConfigureAwait(false);
                }
                else
                {
                    if (ValidateTranslationSnapshot(job) is { } snapshotError)
                    {
                        throw new InvalidOperationException(snapshotError);
                    }

                    if (!File.Exists(sourcePath))
                    {
                        throw new FileNotFoundException($"未找到待翻译的英文字幕：{sourcePath}", sourcePath);
                    }

                    var settings = await _settingsService.LoadAsync(jobToken).ConfigureAwait(false);
                    var configuredExecutablePath = VideoCaptionerExecutable.Resolve(settings.VideoCaptionerPath);
                    apiKey = settings.LlmProfiles
                        .FirstOrDefault(candidate => candidate.Id == job.TranslationProfileId!.Value)?
                        .ApiKey;
                    if (string.IsNullOrWhiteSpace(apiKey))
                    {
                        throw new InvalidOperationException(
                            "原翻译任务使用的 LLM API Key 不存在，请在“设置”中重新保存该配置的 API Key。");
                    }

                    var stagingDirectory = TranslationFiles.CreateStagingDirectory(job.Id);
                    try
                    {
                        var postProcessing = new TranslationPostProcessingOptions(
                            job.TranslationCustomReplacementsEnabled,
                            job.TranslationSanitizeEnabled,
                            job.TranslationTraditionalToSimplifiedEnabled);
                        IReadOnlyList<TextReplacementRule> customReplacements;
                        try
                        {
                            customReplacements = TextReplacementSnapshot.Deserialize(job.TranslationCustomReplacements);
                        }
                        catch (InvalidDataException exception)
                        {
                            throw new InvalidOperationException(
                                $"翻译任务的自定义文本替换快照无效：{exception.Message}", exception);
                        }

                        var request = new SubtitleTranslationRequest(
                            job.Id,
                            sourcePath,
                            stagingDirectory,
                            configuredExecutablePath,
                            job.TranslationApiBase!,
                            apiKey,
                            job.TranslationModel!,
                            job.TranslationBatchSize!.Value,
                            job.TranslationThreadCount!.Value,
                            job.TranslationPrompt,
                            job.TranslationTargetLanguage ?? TranslationJobValidation.DefaultTargetLanguage,
                            postProcessing,
                            customReplacements);
                        var outputChannel = Channel.CreateUnbounded<ProcessOutputLine>(
                            new UnboundedChannelOptions
                            {
                                SingleReader = true,
                                SingleWriter = false,
                                AllowSynchronousContinuations = false
                            });
                        var outputPumpTask = PumpOutputToLogsAsync(outputChannel.Reader, logPath);
                        try
                        {
                            result = await translationService.TranslateAsync(
                                request,
                                line => outputChannel.Writer.TryWrite(line),
                                jobToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            outputChannel.Writer.TryComplete();
                            outputLogFailure = await outputPumpTask.ConfigureAwait(false);
                        }

                        warning = result.WarningMessage;
                        if (!result.IsSuccess)
                        {
                            failure = result.ErrorMessage ?? "VideoCaptioner 字幕翻译失败。";
                        }
                        else if (string.IsNullOrWhiteSpace(result.StagedOutputPath) ||
                                 !File.Exists(result.StagedOutputPath))
                        {
                            failure = "VideoCaptioner 翻译报告成功，但没有找到可用的结果字幕。";
                        }
                        else if (File.Exists(targetPath))
                        {
                            skippedExistingSubtitle = true;
                            warning = CombineMessages(
                                warning,
                                "中文字幕在翻译期间出现，未覆盖已有文件。");
                        }
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                            File.Move(result.StagedOutputPath, targetPath, overwrite: false);
                        }
                    }
                    finally
                    {
                        TranslationFiles.TryDeleteStagingDirectory(job.Id);
                    }
                }

                if (result is not null)
                {
                    await AppendTranslationSummaryAsync(logPath, result).ConfigureAwait(false);
                }

                if (outputLogFailure is not null && failure is null)
                {
                    failure = $"写入运行日志失败：{outputLogFailure.Message}";
                }
            }
            catch (OperationCanceledException) when (workerToken.IsCancellationRequested)
            {
                // Application shutdown: leave Running / CancelRequested for startup recovery.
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

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                failure = failure is null ? null : SensitiveTextRedactor.Redact(failure, apiKey);
                warning = warning is null ? null : SensitiveTextRedactor.Redact(warning, apiKey);
            }

            DownloadJob? finishedJob = null;
            IReadOnlyList<JobStep>? finishedSteps = null;
            await _transitionGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                var latest = await _jobRepository.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false) ?? job;
                var canceled = jobCancellation.IsCancellationRequested ||
                               latest.Status == DownloadJobStatus.CancelRequested;
                var finishedAt = _timeProvider.GetUtcNow();
                var allSteps = (await _jobRepository.GetStepsAsync(jobId, CancellationToken.None).ConfigureAwait(false))
                    .OrderBy(step => step.Sequence)
                    .ToList();
                translationStep = allSteps.FirstOrDefault(step => step.Id == translationStep!.Id) ?? translationStep;
                if (translationStep is not null && !allSteps.Contains(translationStep))
                {
                    allSteps.Add(translationStep);
                }

                latest.FinishedAtUtc = finishedAt;
                latest.EtaText = null;
                latest.ProgressPercent = null;
                latest.VideoProgressPercent = null;
                latest.AudioProgressPercent = null;
                latest.LogPath = logPath;
                latest.ExitCode = skippedExistingSubtitle ? 0 : result?.ExitCode;
                latest.TranslationOutputPath = failure is null && targetPath is not null ? targetPath : null;

                if (canceled)
                {
                    latest.Status = DownloadJobStatus.Cancelled;
                    latest.ErrorSummary = "用户已取消任务。";
                }
                else if (failure is not null || (!skippedExistingSubtitle && result is not { IsSuccess: true }))
                {
                    latest.Status = DownloadJobStatus.Failed;
                    latest.ErrorSummary = Truncate(
                        failure ?? result?.ErrorMessage ?? "VideoCaptioner 字幕翻译失败。",
                        1800);
                }
                else
                {
                    latest.Status = DownloadJobStatus.Completed;
                    latest.ErrorSummary = null;
                }

                var finalWarning = latest.Status == DownloadJobStatus.Completed ? warning : null;
                var finalStepStatus = latest.Status switch
                {
                    DownloadJobStatus.Completed when finalWarning is not null => JobStepStatus.SucceededWithWarning,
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
                        (latest.TranslationOutputPath is null ? string.Empty : $"Subtitle: {latest.TranslationOutputPath}{Environment.NewLine}") +
                        (finalWarning is null ? string.Empty : $"Warning: {finalWarning}{Environment.NewLine}") +
                        (latest.ErrorSummary is null ? string.Empty : $"Error: {latest.ErrorSummary}{Environment.NewLine}"),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Unable to append translation footer: {exception}");
                    if (latest.Status == DownloadJobStatus.Completed)
                    {
                        latest.Status = DownloadJobStatus.Failed;
                        latest.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
                        finalStepStatus = JobStepStatus.Failed;
                        finalWarning = null;
                    }
                }

                if (translationStep is not null)
                {
                    translationStep.Complete(
                        finalStepStatus,
                        finishedAt,
                        latest.ExitCode,
                        failure ?? latest.ErrorSummary ?? finalWarning);
                }

                foreach (var remaining in allSteps.Where(step =>
                             step.Id != translationStep?.Id && step.Status == JobStepStatus.Queued))
                {
                    remaining.Skip(
                        finishedAt,
                        latest.Status == DownloadJobStatus.Cancelled
                            ? "任务已取消，未执行。"
                            : "前序翻译步骤未成功，未执行。");
                }

                await _jobRepository.UpdateAsync(latest, allSteps, CancellationToken.None).ConfigureAwait(false);
                NotifyPlaylistChanged(latest.PlaylistId);
                finishedJob = latest;
                finishedSteps = allSteps;
            }
            finally
            {
                _transitionGate.Release();
            }

            if (finishedJob is not null && finishedSteps is not null)
            {
                await NotifyJobFinishedAsync(finishedJob, finishedSteps).ConfigureAwait(false);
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
                        now,
                        progress.VideoPercent,
                        progress.AudioPercent).ConfigureAwait(false);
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

    private async Task PumpTranscriptionProgressAsync(
        Guid jobId,
        Guid playlistId,
        ChannelReader<FasterWhisperTranscriptionProgress> reader)
    {
        var lastWriteAt = DateTimeOffset.MinValue;
        var highestPercent = -1d;
        try
        {
            await foreach (var progress in reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (progress.Percent < highestPercent)
                {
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
                    Debug.WriteLine($"Unable to persist transcription progress for job {jobId}: {exception}");
                }
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Transcription progress pump stopped for job {jobId}: {exception}");
        }
    }

    private async Task<Exception?> PumpOutputToLogsAsync(
        ChannelReader<ProcessOutputLine> reader,
        string logPath)
    {
        var batch = new StringBuilder();
        var pendingByChannel = new Dictionary<ProcessOutputChannel, string>();
        var streamedCharacters = 0;
        var outputLimitReached = false;
        var lastProgressLogWriteAt = DateTimeOffset.MinValue;

        void AppendFormattedLine(string formattedLine)
        {
            if (outputLimitReached)
            {
                return;
            }

            var formattedLength = formattedLine.Length + Environment.NewLine.Length;
            if (streamedCharacters + formattedLength > MaxStreamedOutputCharacters)
            {
                outputLimitReached = true;
                batch.AppendLine("[output truncated: streamed log character limit reached]");
                return;
            }

            batch.AppendLine(formattedLine);
            streamedCharacters += formattedLength;
        }

        async Task FlushBatchAsync()
        {
            if (batch.Length == 0)
            {
                return;
            }

            var text = batch.ToString();
            batch.Clear();
            await _logWriter.AppendAsync(logPath, text, CancellationToken.None).ConfigureAwait(false);
        }

        async Task FlushPendingLinesAsync(bool throttle)
        {
            if (pendingByChannel.Count == 0)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (throttle && now - lastProgressLogWriteAt < ProgressLogWriteInterval)
            {
                return;
            }

            var pendingLines = pendingByChannel.Values.ToArray();
            pendingByChannel.Clear();
            foreach (var pendingLine in pendingLines)
            {
                AppendFormattedLine(pendingLine);
                if (outputLimitReached)
                {
                    break;
                }
            }

            lastProgressLogWriteAt = now;
            await FlushBatchAsync().ConfigureAwait(false);
        }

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
                    var formattedLine = prefix + line.Text;

                    if (line.IsCarriageReturnUpdate)
                    {
                        // A lone CR rewrites the current terminal line. Only the
                        // latest state per stream belongs in the persistent log,
                        // flushed at a bounded cadence so long downloads visibly
                        // report progress while the process is still running.
                        pendingByChannel[line.Channel] = formattedLine;
                        await FlushPendingLinesAsync(throttle: true).ConfigureAwait(false);
                        continue;
                    }

                    // A normal line finalizes the same logical line on this stream.
                    pendingByChannel.Remove(line.Channel);
                    // Persist another stream's latest in-place state before this
                    // newer complete line, then clear that pending state.
                    await FlushPendingLinesAsync(throttle: false).ConfigureAwait(false);

                    AppendFormattedLine(formattedLine);
                }

                await FlushBatchAsync().ConfigureAwait(false);
            }

            foreach (var pendingLine in pendingByChannel.Values)
            {
                AppendFormattedLine(pendingLine);
            }

            await FlushBatchAsync().ConfigureAwait(false);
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

    private async Task AppendTranscriptionSummaryAsync(string logPath, FasterWhisperTranscriptionResult result)
    {
        try
        {
            await _logWriter.AppendAsync(
                logPath,
                $"Duration: {result.Duration}{Environment.NewLine}",
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to append faster-whisper summary to log {logPath}: {exception}");
        }
    }

    private async Task AppendTranscriptionTimelineAsync(
        string logPath,
        IReadOnlyList<SrtTimelineAdjustment> adjustments)
    {
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("Subtitle timeline normalization:");
            foreach (var adjustment in adjustments)
            {
                var original = $"{SrtParser.FormatTime(adjustment.OriginalStart)} --> {SrtParser.FormatTime(adjustment.OriginalEnd)}";
                var updated = adjustment.Removed
                    ? "removed"
                    : $"{SrtParser.FormatTime(adjustment.NewStart!.Value)} --> {SrtParser.FormatTime(adjustment.NewEnd!.Value)}";
                builder.AppendLine($"  Cue {adjustment.CueIndex}: {original} => {updated}");
            }

            await _logWriter.AppendAsync(logPath, builder.ToString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to append subtitle timeline normalization to log {logPath}: {exception}");
        }
    }

    private async Task AppendTranslationSummaryAsync(string logPath, SubtitleTranslationResult result)
    {
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine($"Duration: {result.Duration}");
            builder.AppendLine($"Retried batches: {result.RetriedBatchCount}");
            builder.AppendLine($"Fallback cues: {result.FallbackCueCount}");
            builder.AppendLine($"Repaired timecodes: {result.RepairedTimecodeCount}");
            if (result.Diagnostics is { } diagnostics)
            {
                if (diagnostics.TimecodeMismatches.Count == 0)
                {
                    builder.AppendLine("Subtitle timecodes: all cues kept source timecodes");
                }
                else
                {
                    builder.AppendLine("Subtitle timecodes (source timecodes kept):");
                    foreach (var mismatch in diagnostics.TimecodeMismatches)
                    {
                        var returned =
                            $"{FormatMilliseconds(mismatch.ReturnedStartMilliseconds)} --> {FormatMilliseconds(mismatch.ReturnedEndMilliseconds)}";
                        builder.AppendLine(
                            $"  Cue {mismatch.CueIndex}: source " +
                            $"{SrtParser.FormatTime(mismatch.SourceStart)} --> {SrtParser.FormatTime(mismatch.SourceEnd)}" +
                            $" (model returned {returned})");
                    }
                }

                if (diagnostics.TraditionalConversionChecked)
                {
                    if (diagnostics.TraditionalConversions.Count == 0)
                    {
                        builder.AppendLine("Traditional characters: none detected");
                    }
                    else
                    {
                        var conversions = string.Join(
                            ", ",
                            diagnostics.TraditionalConversions.Select(item => $"{item.From}→{item.To} ×{item.Count}"));
                        builder.AppendLine($"Traditional characters: {conversions}");
                    }
                }
            }

            await _logWriter.AppendAsync(logPath, builder.ToString(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to append translation summary to job log {logPath}: {exception}");
        }
    }

    private static string FormatMilliseconds(long? milliseconds) =>
        milliseconds is { } value
            ? SrtParser.FormatTime(TimeSpan.FromMilliseconds(Math.Max(0, value)))
            : "none";

    private async Task NotifyJobFinishedAsync(DownloadJob job, IReadOnlyList<JobStep> steps)
    {
        if (_completionNotifier is null ||
            job.Status is not (DownloadJobStatus.Completed or DownloadJobStatus.Failed))
        {
            return;
        }

        try
        {
            var settings = await _settingsService.LoadAsync(CancellationToken.None).ConfigureAwait(false);
            if (!settings.TaskCompletionNotificationEnabled)
            {
                return;
            }

            var orderedSteps = steps.OrderBy(step => step.Sequence).ToList();
            var warning = job.Status == DownloadJobStatus.Completed
                ? orderedSteps.FirstOrDefault(step => step.Status == JobStepStatus.SucceededWithWarning)?.ErrorSummary
                : null;
            var outcome = job.Status == DownloadJobStatus.Failed
                ? JobCompletionOutcome.Failed
                : warning is not null
                    ? JobCompletionOutcome.CompletedWithWarning
                    : JobCompletionOutcome.Completed;
            var detail = outcome switch
            {
                JobCompletionOutcome.Failed => job.ErrorSummary ?? "任务执行失败。",
                JobCompletionOutcome.CompletedWithWarning => warning,
                _ => null
            };
            var context = await _jobRepository.GetContextAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            var stepLabels = orderedSteps
                .Select(step => StepLabel(step.StepType))
                .Distinct()
                .ToList();
            _completionNotifier.NotifyJobCompleted(new JobCompletionNotification(
                job.Id,
                context?.Video.Title ?? "视频任务",
                context?.Playlist.Name,
                outcome,
                stepLabels,
                detail));
        }
        catch (Exception exception)
        {
            // A notification problem must never change the persisted job result.
            Debug.WriteLine($"Unable to publish job completion notification: {exception}");
        }
    }

    private static string StepLabel(JobStepType stepType) => stepType switch
    {
        JobStepType.Download => "下载",
        JobStepType.Transcribe => "转录",
        JobStepType.Translate => "翻译",
        _ => stepType.ToString()
    };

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
        AudioFormatId = source.AudioFormatId,
        VideoFormatSizeBytes = source.VideoFormatSizeBytes,
        AudioFormatSizeBytes = source.AudioFormatSizeBytes,
        KeepIntermediateFiles = source.KeepIntermediateFiles
    };

    private async Task EnqueueStageAsync(
        Guid jobId,
        JobStepType stage,
        CancellationToken cancellationToken)
    {
        switch (stage)
        {
            case JobStepType.Download:
                await _queue.Writer.WriteAsync(jobId, cancellationToken).ConfigureAwait(false);
                break;
            case JobStepType.Transcribe when _transcriber is not null:
                await _transcriptionQueue.Writer.WriteAsync(jobId, cancellationToken).ConfigureAwait(false);
                break;
            case JobStepType.Transcribe:
                break;
            case JobStepType.Translate when _translationService is not null:
                await _translationQueue.Writer.WriteAsync(jobId, cancellationToken).ConfigureAwait(false);
                break;
            case JobStepType.Translate:
                break;
            default:
                throw new NotSupportedException($"任务步骤 {stage} 尚未实现，无法加入执行队列。");
        }
    }

    private async Task CancelWaitingWorkflowAsync(DownloadJob job, CancellationToken cancellationToken)
    {
        var finishedAt = _timeProvider.GetUtcNow();
        var steps = (await _jobRepository.GetStepsAsync(job.Id, cancellationToken).ConfigureAwait(false))
            .OrderBy(step => step.Sequence)
            .ToList();
        job.Status = DownloadJobStatus.Cancelled;
        job.FinishedAtUtc = finishedAt;
        job.ProgressPercent = null;
        job.VideoProgressPercent = null;
        job.AudioProgressPercent = null;
        job.EtaText = null;
        job.ErrorSummary = "用户已取消任务。";
        foreach (var step in steps.Where(step => step.Status is JobStepStatus.Queued or JobStepStatus.Running))
        {
            if (step.Status == JobStepStatus.Running)
            {
                step.Complete(JobStepStatus.Cancelled, finishedAt, step.ExitCode, job.ErrorSummary);
            }
            else
            {
                step.Skip(finishedAt, "任务已取消，未执行。");
            }
        }

        await _jobRepository.UpdateAsync(job, steps, CancellationToken.None).ConfigureAwait(false);
        NotifyPlaylistChanged(job.PlaylistId);
    }

    private static List<JobStep> CreateWorkflowSteps(Guid jobId, TaskWorkflowOptions options)
    {
        var stages = new List<JobStepType>();
        if (options.HasDownloadStep)
        {
            stages.Add(JobStepType.Download);
        }

        if (options.Transcribe)
        {
            stages.Add(JobStepType.Transcribe);
        }

        if (options.Translate)
        {
            stages.Add(JobStepType.Translate);
        }

        return stages.Select((stage, sequence) => CreateStep(jobId, stage, sequence)).ToList();
    }

    private static JobStep CreateStep(Guid jobId, JobStepType stepType, int sequence) => new()
    {
        Id = Guid.NewGuid(),
        JobId = jobId,
        StepType = stepType,
        Sequence = sequence,
        Status = JobStepStatus.Queued,
        ToolName = stepType switch
        {
            JobStepType.Download => "yt-dlp",
            JobStepType.Transcribe => "faster-whisper-xxl",
            JobStepType.Translate => "VideoCaptioner",
            _ => stepType.ToString()
        }
    };

    private static string DescribeOptions(DownloadJobOptions options) =>
        $"video={options.DownloadVideo}, thumbnail={options.DownloadThumbnail}, " +
        $"description={options.DownloadDescription}, videoStream={options.IncludeVideoStream}, " +
        $"videoFormat={options.VideoFormatId ?? "none"}, " +
        $"audioStream={options.IncludeAudioStream}, audioFormat={options.AudioFormatId ?? "none"}, " +
        $"keepIntermediateFiles={options.KeepIntermediateFiles}";

    private static string DescribeTranscriptionOptions(DownloadJob job) =>
        $"model={job.TranscriptionModel}, device=cuda, compute_type=float16, " +
        $"language={(string.IsNullOrWhiteSpace(job.TranscriptionLanguage) ? "auto" : job.TranscriptionLanguage)}, task=transcribe, " +
        $"sentence=true, vad_filter={job.TranscriptionVadFilter}, vad_method=silero_v5_fw, " +
        $"batched={job.TranscriptionUseBatched}, beam_size=5, best_of=5, temperature=0, " +
        $"condition_on_previous_text=true";

    private static string DescribeTranslationOptions(DownloadJob job) =>
        $"profile={job.TranslationProfileName ?? "unknown"}, model={job.TranslationModel ?? "unknown"}, " +
        $"targetLanguage={job.TranslationTargetLanguage ?? TranslationJobValidation.DefaultTargetLanguage}, " +
        $"batchSize={job.TranslationBatchSize?.ToString() ?? "unknown"}, " +
        $"threadCount={job.TranslationThreadCount?.ToString() ?? "unknown"}, " +
        $"customPrompt={(string.IsNullOrWhiteSpace(job.TranslationPrompt) ? "false" : "true")}, " +
        $"postProcess(custom={job.TranslationCustomReplacementsEnabled}, " +
        $"sanitize={job.TranslationSanitizeEnabled}, " +
        $"traditionalToSimplified={job.TranslationTraditionalToSimplifiedEnabled})";

    private static string? ValidateTranslationSnapshot(DownloadJob job)
    {
        if (job.TranslationProfileId is not { } profileId || profileId == Guid.Empty)
        {
            return "翻译任务缺少有效的 LLM 配置快照。";
        }

        if (string.IsNullOrWhiteSpace(job.TranslationApiBase) ||
            string.IsNullOrWhiteSpace(job.TranslationModel))
        {
            return "翻译任务缺少 LLM API 地址或模型快照。";
        }

        if (LlmProfileValidation.ValidateApiBase(job.TranslationApiBase) is { } apiBaseError)
        {
            return $"翻译任务的 API 地址快照无效：{apiBaseError}";
        }

        if (job.TranslationBatchSize is not (>= LlmTranslationSettingsValidation.MinBatchSize and <= LlmTranslationSettingsValidation.MaxBatchSize) ||
            job.TranslationThreadCount is not (>= LlmTranslationSettingsValidation.MinThreadCount and <= LlmTranslationSettingsValidation.MaxThreadCount))
        {
            return "翻译任务的批处理大小或并发数快照无效。";
        }

        try
        {
            var rules = TextReplacementSnapshot.Deserialize(job.TranslationCustomReplacements);
            if (TextReplacementRuleValidation.ValidateRuleSet(rules) is { } rulesError)
            {
                return $"翻译任务的自定义文本替换快照无效：{rulesError}";
            }
        }
        catch (InvalidDataException exception)
        {
            return $"翻译任务的自定义文本替换快照无效：{exception.Message}";
        }

        return null;
    }

    private static string? CombineMessages(params string?[] messages)
    {
        var parts = messages.Where(message => !string.IsNullOrWhiteSpace(message)).Select(message => message!.Trim()).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
