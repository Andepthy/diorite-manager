using DioriteManager.Application.Processes;
using DioriteManager.Application.Transcription;

namespace DioriteManager.Infrastructure.Transcription;

/// <summary>
/// Runs faster-whisper-xxl through the shared ProcessRunner using the checked defaults
/// from the manual download/transcription workflow. Unknown progress formats are left
/// to the job UI's indeterminate indicator; stdout/stderr are streamed into job logs.
/// </summary>
public sealed class FasterWhisperAdapter(IProcessRunner processRunner) : IFasterWhisperTranscriber
{
    public const string DefaultModel = "large-v3-turbo";
    public const string DefaultDevice = "cuda";
    public const string DefaultComputeType = "float16";
    public const string DefaultLanguage = "en";
    public const int KnownCrashOnExitCode = unchecked((int)0xC0000409);
    private static readonly TimeSpan TranscriptionTimeout = TimeSpan.FromHours(6);

    public async Task<FasterWhisperTranscriptionResult> TranscribeAsync(
        FasterWhisperTranscriptionRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Path.IsPathFullyQualified(request.VideoPath) || !File.Exists(request.VideoPath))
        {
            throw new FileNotFoundException($"找不到待转录的媒体文件：{request.VideoPath}", request.VideoPath);
        }

        if (!Path.IsPathFullyQualified(request.OutputDirectory))
        {
            throw new InvalidOperationException("转录输出目录必须是绝对路径。");
        }

        var outputDirectory = Path.GetFullPath(request.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var executablePath = FasterWhisperExecutable.Resolve(request.ConfiguredExecutablePath);
        var arguments = BuildArguments(request);
        var result = await processRunner.RunAsync(
            new ProcessRunRequest(
                executablePath,
                arguments,
                outputDirectory,
                TranscriptionTimeout,
                MaxOutputCharacters: 2_000_000,
                MaxErrorCharacters: 1_000_000),
            onOutputLine,
            cancellationToken).ConfigureAwait(false);

        var expectedPath = Path.Combine(
            outputDirectory,
            Path.GetFileNameWithoutExtension(request.VideoPath) + ".srt");
        var fileExists = File.Exists(expectedPath);
        var outputReady = fileExists && new FileInfo(expectedPath).Length > 0;
        if (result.Status == ProcessRunStatus.TimedOut)
        {
            return new FasterWhisperTranscriptionResult(
                false,
                null,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                "faster-whisper-xxl 转录超时。",
                null,
                outputReady ? expectedPath : null);
        }

        if (!outputReady)
        {
            var reason = fileExists ? "生成的 SRT 文件为空（可能未检测到语音）" : "没有生成 SRT 文件";
            var detail = result.ExitCode == 0
                ? string.Empty
                : $" {SummarizeError(result.StandardError, result.StandardOutput)}";
            return new FasterWhisperTranscriptionResult(
                false,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                $"faster-whisper-xxl 已退出（退出码 {result.ExitCode?.ToString() ?? "未知"}），{reason}。{detail}",
                null,
                null);
        }

        if (result.ExitCode == 0)
        {
            return new FasterWhisperTranscriptionResult(
                true,
                0,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                null,
                null,
                expectedPath);
        }

        if (result.ExitCode == KnownCrashOnExitCode)
        {
            return new FasterWhisperTranscriptionResult(
                true,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                null,
                "faster-whisper-xxl 以已知的 0xC0000409 异常退出，但 SRT 已生成，按工作流约定视为转录成功。",
                expectedPath);
        }

        var failureDetail = SummarizeError(result.StandardError, result.StandardOutput);
        return new FasterWhisperTranscriptionResult(
            false,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.Duration,
            $"faster-whisper-xxl 转录失败（退出码 {result.ExitCode?.ToString() ?? "未知"}）；SRT 虽已生成，但退出状态异常，请检查日志。{failureDetail}",
            null,
            expectedPath);
    }

    public static IReadOnlyList<string> BuildArguments(FasterWhisperTranscriptionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var arguments = new List<string>
        {
            request.VideoPath,
            "--model", request.Model,
            "--device", DefaultDevice,
            "--compute_type", DefaultComputeType,
        };
        if (!string.IsNullOrWhiteSpace(request.Language))
        {
            arguments.Add("--language");
            arguments.Add(request.Language.Trim());
        }

        arguments.AddRange(
        [
            "--task", "transcribe",
            "--sentence",
            "--vad_filter", request.VadFilter ? "true" : "false",
            "--vad_method", "silero_v5_fw",
            // faster-whisper-xxl plays a beep when it finishes; the app reports task
            // completion itself (in-app InfoBar and optional Windows notification).
            "--beep_off"
        ]);
        if (request.UseBatched)
        {
            arguments.Add("--batched");
        }

        arguments.AddRange(
        [
            "--beam_size", "5",
            "--best_of", "5",
            "--temperature", "0",
            "--condition_on_previous_text", "true",
            "--print_progress",
            "--output_format", "srt",
            "--output_dir", request.OutputDirectory
        ]);
        return arguments;
    }

    private static string SummarizeError(string standardError, string standardOutput)
    {
        var lines = (string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = string.Join(" | ", lines.TakeLast(3));
        if (string.IsNullOrWhiteSpace(summary))
        {
            return "无错误输出。";
        }

        return summary.Length <= 500 ? summary : summary[..500] + "…";
    }
}
