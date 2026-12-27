using System.Globalization;
using System.Text;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Translation;

namespace DioriteManager.Infrastructure.Translation;

/// <summary>
/// Long-lived task-scoped adapter for VideoCaptioner's subtitle translation CLI. Every
/// invocation gets an isolated user profile, a task-owned config file, explicit non-secret
/// overrides, and the API key only through child-process environment variables.
/// </summary>
public sealed class VideoCaptionerExecutor(IProcessRunner processRunner) : IVideoCaptionerExecutor
{
    private static readonly TimeSpan TranslationTimeout = TimeSpan.FromHours(6);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<VideoCaptionerExecutionResult> ExecuteAsync(
        VideoCaptionerExecutionRequest request,
        Action<ProcessOutputLine>? onOutputLine = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Path.IsPathFullyQualified(request.InputSrtPath) || !File.Exists(request.InputSrtPath))
        {
            throw new FileNotFoundException($"找不到待翻译的字幕文件：{request.InputSrtPath}", request.InputSrtPath);
        }

        if (!Path.IsPathFullyQualified(request.StagingDirectory))
        {
            throw new InvalidOperationException("翻译暂存目录必须是绝对路径。");
        }

        if (!Path.IsPathFullyQualified(request.OutputJsonPath))
        {
            throw new InvalidOperationException("翻译结果路径必须是绝对路径。");
        }

        if (request.BatchSize <= 0 || request.ThreadCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "批处理大小和线程数必须大于零。");
        }

        var stagingDirectory = Path.GetFullPath(request.StagingDirectory);
        Directory.CreateDirectory(stagingDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.OutputJsonPath))!);
        var executablePath = VideoCaptionerExecutable.Resolve(request.ConfiguredExecutablePath);
        var configPath = EnsureConfigFile(stagingDirectory);

        var invocationName = Path.GetFileNameWithoutExtension(request.OutputJsonPath);
        var profileDirectory = Path.Combine(stagingDirectory, "video-captioner-profile", invocationName);
        var localAppData = Path.Combine(profileDirectory, "AppData", "Local");
        var roamingAppData = Path.Combine(profileDirectory, "AppData", "Roaming");
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(roamingAppData);

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOME"] = profileDirectory,
            ["USERPROFILE"] = profileDirectory,
            ["LOCALAPPDATA"] = localAppData,
            ["APPDATA"] = roamingAppData,
            ["OPENAI_API_KEY"] = request.ApiKey,
            ["VIDEOCAPTIONER_LLM_API_KEY"] = request.ApiKey,
            ["OPENAI_BASE_URL"] = request.ApiBase,
            ["VIDEOCAPTIONER_LLM_API_BASE"] = request.ApiBase,
            ["OPENAI_MODEL"] = request.Model,
            ["VIDEOCAPTIONER_LLM_MODEL"] = request.Model,
            ["VIDEOCAPTIONER_TARGET_LANG"] = request.TargetLanguage
        };

        var arguments = BuildArguments(request, configPath);
        var result = await processRunner.RunAsync(
            new ProcessRunRequest(
                executablePath,
                arguments,
                stagingDirectory,
                TranslationTimeout,
                MaxOutputCharacters: 2_000_000,
                MaxErrorCharacters: 1_000_000,
                EnvironmentVariables: environment),
            onOutputLine,
            cancellationToken).ConfigureAwait(false);

        if (result.Status == ProcessRunStatus.TimedOut)
        {
            return new VideoCaptionerExecutionResult(
                false,
                null,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                "VideoCaptioner 字幕翻译超时。");
        }

        if (result.ExitCode == 0)
        {
            return new VideoCaptionerExecutionResult(
                true,
                0,
                result.StandardOutput,
                result.StandardError,
                result.Duration,
                null);
        }

        var detail = SummarizeError(result.StandardError, result.StandardOutput);
        return new VideoCaptionerExecutionResult(
            false,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.Duration,
            $"VideoCaptioner 字幕翻译失败（退出码 {result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "未知"}）。{detail}");
    }

    public static IReadOnlyList<string> BuildArguments(
        VideoCaptionerExecutionRequest request,
        string configPath)
    {
        ArgumentNullException.ThrowIfNull(request);
        var arguments = new List<string>
        {
            "subtitle",
            request.InputSrtPath,
            "--config", configPath,
            "--no-optimize",
            "--no-split",
            "--translator", "llm",
            "--target-language", request.TargetLanguage,
            "--model", request.Model,
            "--api-base", request.ApiBase
        };
        if (!string.IsNullOrWhiteSpace(request.PromptFilePath))
        {
            arguments.Add("--prompt-file");
            arguments.Add(request.PromptFilePath);
        }

        arguments.AddRange(
        [
            "--thread-num", request.ThreadCount.ToString(CultureInfo.InvariantCulture),
            "--batch-size", request.BatchSize.ToString(CultureInfo.InvariantCulture),
            "--format", "json",
            "-o", request.OutputJsonPath,
            "-v"
        ]);
        return arguments;
    }

    private static string EnsureConfigFile(string stagingDirectory)
    {
        var configPath = Path.Combine(stagingDirectory, "videocaptioner.toml");
        if (!File.Exists(configPath))
        {
            File.WriteAllText(
                configPath,
                "# Task-scoped configuration for Diorite Manager. Values are passed on the command line.\n",
                Utf8NoBom);
        }

        return configPath;
    }

    private static string SummarizeError(string standardError, string standardOutput)
    {
        var lines = (string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = string.Join(" | ", lines.TakeLast(3));
        if (string.IsNullOrWhiteSpace(summary))
        {
            return "没有错误输出。";
        }

        return summary.Length <= 500 ? summary : summary[..500] + "…";
    }
}
