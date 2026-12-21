using System.Diagnostics;
using System.Threading.Channels;
using DioriteManager.Application.Downloads;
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
}

/// <summary>
/// Persists queued download tasks, runs a bounded in-process worker queue, and
/// mirrors progress to the owning playlist item. Two workers is the documented
/// default for the yt-dlp download task category.
/// </summary>
public sealed class DownloadJobService : IDownloadJobService, IAsyncDisposable
{
    private const int DownloadWorkerCount = 2;
    private const int QueueCapacity = 64;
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
        var validationError = DownloadJobValidation.Validate(options);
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

        if (!await _jobRepository.AddAsync(job, cancellationToken).ConfigureAwait(false))
        {
            return DownloadJobCreateResult.Failure("无法创建任务：视频不存在，或该视频已有进行中的任务。");
        }

        NotifyPlaylistChanged(job.PlaylistId);
        await _queue.Writer.WriteAsync(job.Id, cancellationToken).ConfigureAwait(false);
        return DownloadJobCreateResult.Success(job.Id);
    }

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

        _shutdown.Dispose();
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

    private async Task ProcessJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobRepository.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || job.Status != DownloadJobStatus.Queued)
        {
            return;
        }

        var startedAt = _timeProvider.GetUtcNow();
        job.Status = DownloadJobStatus.Running;
        job.StartedAtUtc = startedAt;
        job.FinishedAtUtc = null;
        job.ProgressPercent = 0;
        job.EtaText = null;
        job.ErrorSummary = null;
        var logPath = _logWriter.GetLogPath(jobId);
        job.LogPath = logPath;
        if (!await _jobRepository.UpdateAsync(job, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        NotifyPlaylistChanged(job.PlaylistId);

        YtDlpDownloadResult? result = null;
        string? failure = null;
        try
        {
            await _logWriter.AppendAsync(
                logPath,
                $"Job ID: {job.Id}{Environment.NewLine}" +
                $"Tool: yt-dlp{Environment.NewLine}" +
                $"Started: {startedAt:O}{Environment.NewLine}",
                cancellationToken).ConfigureAwait(false);

            var context = await _jobRepository.GetContextAsync(jobId, cancellationToken).ConfigureAwait(false)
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
            var settings = await _settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
            await _logWriter.AppendAsync(
                logPath,
                $"Video ID: {context.Video.ExternalId}{Environment.NewLine}" +
                $"Working directory: {workingDirectory}{Environment.NewLine}" +
                $"Options: {DescribeOptions(context.Job.Options)}{Environment.NewLine}",
                cancellationToken).ConfigureAwait(false);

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

            var pumpTask = PumpProgressAsync(jobId, job.PlaylistId, progressChannel.Reader);
            try
            {
                result = await _downloader.DownloadAsync(
                    request,
                    progress => progressChannel.Writer.TryWrite(progress),
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                progressChannel.Writer.TryComplete();
                await pumpTask.ConfigureAwait(false);
            }

            if (!result.IsSuccess)
            {
                failure = result.ErrorMessage ?? "yt-dlp 下载失败。";
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            failure = exception.Message;
        }

        if (result is not null)
        {
            await AppendDownloadOutputAsync(logPath, result).ConfigureAwait(false);
        }

        job.FinishedAtUtc = _timeProvider.GetUtcNow();
        if (failure is null)
        {
            job.Status = DownloadJobStatus.Completed;
            job.ProgressPercent = 100;
            job.EtaText = null;
            job.ErrorSummary = null;
        }
        else
        {
            job.Status = DownloadJobStatus.Failed;
            job.ProgressPercent = null;
            job.EtaText = null;
            job.ErrorSummary = Truncate(failure, 1800);
        }

        try
        {
            await _logWriter.AppendAsync(
                logPath,
                $"Finished: {job.FinishedAtUtc:O}{Environment.NewLine}" +
                $"Status: {job.Status}{Environment.NewLine}" +
                (job.ErrorSummary is null ? string.Empty : $"Error: {job.ErrorSummary}{Environment.NewLine}"),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Debug.WriteLine($"Unable to append job footer to {logPath}: {exception}");
            if (job.Status == DownloadJobStatus.Completed)
            {
                job.Status = DownloadJobStatus.Failed;
                job.ProgressPercent = null;
                job.ErrorSummary = Truncate($"写入任务日志失败：{exception.Message}", 1800);
            }
        }

        await _jobRepository.UpdateAsync(job, cancellationToken).ConfigureAwait(false);
        NotifyPlaylistChanged(job.PlaylistId);
    }

    private async Task PumpProgressAsync(
        Guid jobId,
        Guid playlistId,
        ChannelReader<YtDlpDownloadProgress> reader)
    {
        var lastWriteAt = DateTimeOffset.MinValue;
        try
        {
            await foreach (var progress in reader.ReadAllAsync().ConfigureAwait(false))
            {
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

    private async Task AppendDownloadOutputAsync(string logPath, YtDlpDownloadResult result)
    {
        try
        {
            await _logWriter.AppendAsync(
                logPath,
                $"Exit code: {result.ExitCode?.ToString() ?? "none"}{Environment.NewLine}" +
                $"Duration: {result.Duration}{Environment.NewLine}" +
                $"Output files found: {result.OutputFileCount}{Environment.NewLine}" +
                $"--- stdout ---{Environment.NewLine}{result.StandardOutput}{Environment.NewLine}" +
                $"--- stderr ---{Environment.NewLine}{result.StandardError}{Environment.NewLine}").ConfigureAwait(false);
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
        AudioQuality = source.AudioQuality
    };

    private static string DescribeOptions(DownloadJobOptions options) =>
        $"video={options.DownloadVideo}, thumbnail={options.DownloadThumbnail}, " +
        $"description={options.DownloadDescription}, videoStream={options.IncludeVideoStream}, " +
        $"videoCodec={options.VideoCodec}, videoQuality={options.VideoQuality}, " +
        $"audioStream={options.IncludeAudioStream}, audioCodec={options.AudioCodec}, " +
        $"audioQuality={options.AudioQuality}";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
