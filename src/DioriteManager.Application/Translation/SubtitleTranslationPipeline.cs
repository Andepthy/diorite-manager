using System.Text;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Subtitles;

namespace DioriteManager.Application.Translation;

/// <summary>
/// Validates and merges VideoCaptioner's structured translation result. Empty chunks are
/// reworked once per original batch, then fall back to the English source. Returned
/// timestamps are never trusted for the final subtitle; source timestamps are always kept.
/// </summary>
public sealed class SubtitleTranslationPipeline(IVideoCaptionerExecutor executor)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<SubtitleTranslationPipelineResult> TranslateAsync(
        SubtitleTranslationRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default,
        Func<string, string>? postProcessTranslation = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(executor);
        if (!File.Exists(request.SourceSrtPath))
        {
            return Failed($"找不到待翻译的英文字幕：{request.SourceSrtPath}");
        }

        if (request.BatchSize <= 0 || request.ThreadCount <= 0)
        {
            return Failed("翻译批处理大小和线程数必须大于零。");
        }

        var sourceText = await File.ReadAllTextAsync(request.SourceSrtPath, cancellationToken).ConfigureAwait(false);
        var sourceCues = SrtParser.Parse(sourceText).Cues;
        var stagingDirectory = Path.GetFullPath(request.StagingDirectory);
        Directory.CreateDirectory(stagingDirectory);

        var inputPath = Path.Combine(stagingDirectory, "source.srt");
        await File.WriteAllTextAsync(inputPath, sourceText, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        string? promptFilePath = null;
        if (!string.IsNullOrWhiteSpace(request.Prompt))
        {
            promptFilePath = Path.Combine(stagingDirectory, "prompt.txt");
            await File.WriteAllTextAsync(promptFilePath, request.Prompt, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
        }

        var initialOutputPath = Path.Combine(stagingDirectory, "initial.json");
        var initial = await executor.ExecuteAsync(
            CreateExecutionRequest(request, inputPath, initialOutputPath, promptFilePath),
            onOutputLine,
            cancellationToken).ConfigureAwait(false);
        if (!initial.IsSuccess)
        {
            return Failed(
                initial.ErrorMessage ?? $"VideoCaptioner 翻译失败（退出码 {initial.ExitCode?.ToString() ?? "未知"}）。",
                initial.ExitCode);
        }

        if (!File.Exists(initialOutputPath))
        {
            return Failed("VideoCaptioner 报告成功，但没有生成翻译结果文件。", initial.ExitCode);
        }

        VideoCaptionerJsonDocument initialDocument;
        try
        {
            initialDocument = VideoCaptionerJsonParser.Parse(
                await File.ReadAllTextAsync(initialOutputPath, cancellationToken).ConfigureAwait(false),
                sourceCues.Count);
        }
        catch (InvalidDataException exception)
        {
            return Failed(exception.Message, initial.ExitCode);
        }

        var translations = new string?[sourceCues.Count];
        var mismatchedTimecodes = new Dictionary<int, SubtitleTimecodeMismatch>();
        for (var index = 0; index < sourceCues.Count; index++)
        {
            if (!initialDocument.Segments.TryGetValue(index + 1, out var segment) ||
                NormalizeTranslation(segment.TranslatedText) is not { } translated)
            {
                continue;
            }

            translations[index] = translated;
            if (TimecodeDiffers(sourceCues[index], segment))
            {
                mismatchedTimecodes[index] = CreateTimecodeMismatch(sourceCues[index], segment);
            }
        }

        var extraKeyCount = initialDocument.ExtraKeyCount;
        var retriedBatchCount = 0;
        foreach (var batch in Enumerable.Range(0, sourceCues.Count)
                     .Where(index => translations[index] is null)
                     .GroupBy(index => index / request.BatchSize)
                     .OrderBy(group => group.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            retriedBatchCount++;
            var positions = batch.ToList();
            var retryCues = positions
                .Select((position, localIndex) => sourceCues[position] with { Index = localIndex + 1 })
                .ToList();
            var retryInputPath = Path.Combine(stagingDirectory, $"retry-batch-{batch.Key + 1}.srt");
            var retryOutputPath = Path.Combine(stagingDirectory, $"retry-batch-{batch.Key + 1}.json");
            await File.WriteAllTextAsync(
                retryInputPath,
                SubtitleSrtWriter.Write(retryCues),
                Utf8NoBom,
                cancellationToken).ConfigureAwait(false);

            VideoCaptionerExecutionResult retryExecution;
            try
            {
                retryExecution = await executor.ExecuteAsync(
                    CreateExecutionRequest(request, retryInputPath, retryOutputPath, promptFilePath),
                    onOutputLine,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // The fallback below is the visible outcome; the failed rework attempt
                // does not fail the whole translation or trigger another retry.
                continue;
            }

            if (!retryExecution.IsSuccess || !File.Exists(retryOutputPath))
            {
                continue;
            }

            VideoCaptionerJsonDocument retryDocument;
            try
            {
                retryDocument = VideoCaptionerJsonParser.Parse(
                    await File.ReadAllTextAsync(retryOutputPath, cancellationToken).ConfigureAwait(false),
                    retryCues.Count);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            extraKeyCount += retryDocument.ExtraKeyCount;
            for (var localIndex = 0; localIndex < positions.Count; localIndex++)
            {
                if (!retryDocument.Segments.TryGetValue(localIndex + 1, out var segment) ||
                    NormalizeTranslation(segment.TranslatedText) is not { } translated)
                {
                    continue;
                }

                var originalIndex = positions[localIndex];
                translations[originalIndex] = translated;
                if (TimecodeDiffers(sourceCues[originalIndex], segment))
                {
                    mismatchedTimecodes[originalIndex] = CreateTimecodeMismatch(sourceCues[originalIndex], segment);
                }
            }
        }

        var resultCues = new List<SubtitleCue>(sourceCues.Count);
        var fallbackCount = 0;
        for (var index = 0; index < sourceCues.Count; index++)
        {
            var translated = translations[index];
            if (translated is null)
            {
                fallbackCount++;
                translated = sourceCues[index].Text;
            }
            else if (postProcessTranslation is not null)
            {
                var processed = postProcessTranslation(translated);
                if (!string.IsNullOrWhiteSpace(processed))
                {
                    translated = processed;
                }
            }

            resultCues.Add(sourceCues[index] with { Text = translated });
        }

        var warnings = new List<string>();
        if (fallbackCount > 0)
        {
            warnings.Add($"{fallbackCount} 条字幕在批次返工 1 次后仍无译文，已回退为英文原文。");
        }

        if (mismatchedTimecodes.Count > 0)
        {
            warnings.Add($"{mismatchedTimecodes.Count} 条字幕的返回时间码与源字幕不一致，已使用源字幕时间码。");
        }

        if (extraKeyCount > 0)
        {
            warnings.Add($"已忽略 {extraKeyCount} 条额外返回的字幕片段。");
        }

        return new SubtitleTranslationPipelineResult(
            true,
            resultCues,
            null,
            warnings.Count == 0 ? null : string.Join(" ", warnings),
            retriedBatchCount,
            fallbackCount,
            mismatchedTimecodes.Count,
            initial.ExitCode,
            mismatchedTimecodes
                .OrderBy(pair => pair.Key)
                .Select(pair => pair.Value)
                .ToList());
    }

    private static VideoCaptionerExecutionRequest CreateExecutionRequest(
        SubtitleTranslationRequest request,
        string inputPath,
        string outputPath,
        string? promptFilePath) => new(
        inputPath,
        outputPath,
        request.StagingDirectory,
        request.ConfiguredExecutablePath,
        request.ApiBase,
        request.ApiKey,
        request.Model,
        request.BatchSize,
        request.ThreadCount,
        request.TargetLanguage,
        promptFilePath);

    private static string? NormalizeTranslation(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static bool TimecodeDiffers(SubtitleCue source, VideoCaptionerJsonSegment segment) =>
        segment.StartMilliseconds != (long)Math.Round(source.Start.TotalMilliseconds) ||
        segment.EndMilliseconds != (long)Math.Round(source.End.TotalMilliseconds);

    private static SubtitleTimecodeMismatch CreateTimecodeMismatch(
        SubtitleCue source,
        VideoCaptionerJsonSegment segment) =>
        new(
            source.Index,
            source.Start,
            source.End,
            segment.StartMilliseconds,
            segment.EndMilliseconds);

    private static SubtitleTranslationPipelineResult Failed(string message, int? exitCode = null) =>
        new(false, [], message, null, 0, 0, 0, exitCode, []);
}
