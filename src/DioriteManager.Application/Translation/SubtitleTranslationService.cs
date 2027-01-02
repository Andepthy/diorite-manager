using System.Diagnostics;
using System.Text;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Subtitles;

namespace DioriteManager.Application.Translation;

/// <summary>
/// Runs the subtitle translation pipeline, applies optional application-side Chinese
/// post-processing to translated cues, and writes a validated staged SRT. The task
/// worker owns moving the staged file to its formal location.
/// </summary>
public sealed class SubtitleTranslationService(
    IVideoCaptionerExecutor executor,
    ITraditionalToSimplifiedConverter? traditionalToSimplifiedConverter = null) : ISubtitleTranslationService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<SubtitleTranslationResult> TranslateAsync(
        SubtitleTranslationRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        Action<ProcessOutputLine>? redactedOutput = onOutputLine is null
            ? null
            : line => onOutputLine(line with
            {
                Text = SensitiveTextRedactor.Redact(line.Text, request.ApiKey)
            });

        try
        {
            Func<string, string>? postProcessTranslation = null;
            SubtitleProcessingDiagnosticsCollector? diagnosticsCollector = null;
            if (request.PostProcessing is { IsEnabled: true } postProcessing)
            {
                var postProcessor = new ChineseSubtitlePostProcessor(
                    traditionalToSimplifiedConverter ?? new OpenCcTraditionalToSimplifiedConverter());
                var customRules = request.CustomReplacements ?? [];
                diagnosticsCollector = new SubtitleProcessingDiagnosticsCollector
                {
                    TraditionalConversionChecked = postProcessing.ConvertTraditionalToSimplified
                };
                postProcessTranslation = text => postProcessor.Process(
                    text,
                    postProcessing,
                    customRules,
                    diagnosticsCollector);
            }

            var pipeline = new SubtitleTranslationPipeline(executor);
            var result = await pipeline
                .TranslateAsync(request, redactedOutput, cancellationToken, postProcessTranslation)
                .ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return new SubtitleTranslationResult(
                    false,
                    null,
                    SensitiveTextRedactor.Redact(result.ErrorMessage ?? "字幕翻译失败。", request.ApiKey),
                    null,
                    result.RetriedBatchCount,
                    result.FallbackCueCount,
                    result.RepairedTimecodeCount,
                    result.ExitCode,
                    stopwatch.Elapsed);
            }

            var diagnostics = (diagnosticsCollector ?? new SubtitleProcessingDiagnosticsCollector())
                .Build(result.TimecodeMismatches ?? []);
            var srt = SubtitleSrtWriter.Write(result.Cues);
            _ = SrtParser.Parse(srt);
            var stagedOutputPath = Path.Combine(Path.GetFullPath(request.StagingDirectory), "translated-zh.srt");
            await File.WriteAllTextAsync(stagedOutputPath, srt, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            return new SubtitleTranslationResult(
                true,
                stagedOutputPath,
                null,
                result.WarningMessage,
                result.RetriedBatchCount,
                result.FallbackCueCount,
                result.RepairedTimecodeCount,
                result.ExitCode,
                stopwatch.Elapsed,
                diagnostics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new SubtitleTranslationResult(
                false,
                null,
                SensitiveTextRedactor.Redact($"字幕翻译失败：{exception.Message}", request.ApiKey),
                null,
                0,
                0,
                0,
                null,
                stopwatch.Elapsed);
        }
        finally
        {
            stopwatch.Stop();
        }
    }
}
