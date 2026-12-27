using DioriteManager.Application.Processes;
using DioriteManager.Application.Translation;
using DioriteManager.Infrastructure.Translation;

namespace DioriteManager.Infrastructure.Tests;

public sealed class VideoCaptionerExecutorTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"diorite-video-captioner-tests-{Guid.NewGuid():N}");
    private readonly string _staging;
    private readonly string _inputPath;
    private readonly string _outputPath;
    private readonly string _executablePath;
    private readonly string _promptPath;

    public VideoCaptionerExecutorTests()
    {
        Directory.CreateDirectory(_root);
        _staging = Path.Combine(_root, "stage");
        Directory.CreateDirectory(_staging);
        _inputPath = Path.Combine(_staging, "source.srt");
        _outputPath = Path.Combine(_staging, "initial.json");
        _executablePath = Path.Combine(_root, "VideoCaptioner.exe");
        _promptPath = Path.Combine(_staging, "prompt.txt");
        File.WriteAllText(_inputPath, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");
        File.WriteAllText(_executablePath, string.Empty);
        File.WriteAllText(_promptPath, "Keep terminology.");
    }

    [Fact]
    public void BuildArguments_UsesOnlyTranslationAndStructuredOutput()
    {
        var request = Request();
        var configPath = Path.Combine(_staging, "videocaptioner.toml");

        var arguments = VideoCaptionerExecutor.BuildArguments(request, configPath).ToList();

        Assert.Equal("subtitle", arguments[0]);
        Assert.Equal(_inputPath, arguments[1]);
        AssertPairs(arguments, "--config", configPath);
        Assert.Contains("--no-optimize", arguments);
        Assert.Contains("--no-split", arguments);
        Assert.DoesNotContain("--no-translate", arguments);
        AssertPairs(arguments, "--translator", "llm");
        AssertPairs(arguments, "--target-language", "zh-Hans");
        AssertPairs(arguments, "--model", "test-model");
        AssertPairs(arguments, "--api-base", "https://api.example.test/v1");
        AssertPairs(arguments, "--prompt-file", _promptPath);
        AssertPairs(arguments, "--thread-num", "7");
        AssertPairs(arguments, "--batch-size", "30");
        AssertPairs(arguments, "--format", "json");
        AssertPairs(arguments, "-o", _outputPath);
        Assert.Contains("-v", arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains("test-secret", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildArguments_OmitsPromptFileWhenPromptIsBlank()
    {
        var arguments = VideoCaptionerExecutor.BuildArguments(
            Request(promptFilePath: null),
            Path.Combine(_staging, "videocaptioner.toml"));

        Assert.DoesNotContain("--prompt-file", arguments);
    }

    [Fact]
    public async Task ExecuteAsync_UsesIsolatedProfileAndPassesSecretOnlyThroughEnvironment()
    {
        var runner = new StubProcessRunner((request, _) =>
        {
            File.WriteAllText(_outputPath, "{\"1\": {\"translated_subtitle\": \"你好\"}}");
            return Result(0);
        });
        var executor = new VideoCaptionerExecutor(runner);

        var result = await executor.ExecuteAsync(Request());

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(0, result.ExitCode);
        var processRequest = Assert.IsType<ProcessRunRequest>(runner.LastRequest);
        Assert.Equal(Path.GetFullPath(_executablePath), processRequest.FileName);
        Assert.Equal(Path.GetFullPath(_staging), processRequest.WorkingDirectory);
        Assert.DoesNotContain(processRequest.Arguments, argument => argument.Contains("test-secret", StringComparison.Ordinal));
        var environment = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(processRequest.EnvironmentVariables);
        Assert.Equal("test-secret", environment["OPENAI_API_KEY"]);
        Assert.Equal("test-secret", environment["VIDEOCAPTIONER_LLM_API_KEY"]);
        Assert.Equal("https://api.example.test/v1", environment["OPENAI_BASE_URL"]);
        Assert.Equal("test-model", environment["OPENAI_MODEL"]);
        Assert.StartsWith(Path.GetFullPath(_staging), environment["USERPROFILE"], StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(_staging), environment["HOME"], StringComparison.OrdinalIgnoreCase);
        var configPath = Path.Combine(_staging, "videocaptioner.toml");
        Assert.True(File.Exists(configPath));
        Assert.DoesNotContain("test-secret", await File.ReadAllTextAsync(configPath));
        Assert.Contains("subtitle", processRequest.Arguments);
        Assert.Contains("--no-optimize", processRequest.Arguments);
        Assert.Contains("--prompt-file", processRequest.Arguments);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFailureForNonzeroExit()
    {
        var runner = new StubProcessRunner((_, _) => Result(5, string.Empty, "authentication failed"));
        var executor = new VideoCaptionerExecutor(runner);

        var result = await executor.ExecuteAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Equal(5, result.ExitCode);
        Assert.Contains("退出码 5", result.ErrorMessage);
        Assert.Contains("authentication failed", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFailureWhenProcessTimesOut()
    {
        var runner = new StubProcessRunner((_, _) => new ProcessRunResult(
            ProcessRunStatus.TimedOut,
            null,
            string.Empty,
            string.Empty,
            TimeSpan.FromSeconds(1),
            false,
            false));
        var executor = new VideoCaptionerExecutor(runner);

        var result = await executor.ExecuteAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.ExitCode);
        Assert.Contains("超时", result.ErrorMessage);
    }

    [Fact]
    public void ResolveExecutable_AcceptsConfiguredPathAndRejectsRelativeOrMissingPath()
    {
        Assert.Equal(Path.GetFullPath(_executablePath), VideoCaptionerExecutable.Resolve(_executablePath));
        Assert.Throws<InvalidOperationException>(() => VideoCaptionerExecutable.Resolve("VideoCaptioner.exe"));
        Assert.Throws<FileNotFoundException>(() =>
            VideoCaptionerExecutable.Resolve(Path.Combine(_root, "missing.exe")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private VideoCaptionerExecutionRequest Request(string? promptFilePath = "__default__") => new(
        _inputPath,
        _outputPath,
        _staging,
        _executablePath,
        "https://api.example.test/v1",
        "test-secret",
        "test-model",
        30,
        7,
        "zh-Hans",
        promptFilePath == "__default__" ? _promptPath : promptFilePath);

    private static ProcessRunResult Result(int exitCode, string stdout = "", string stderr = "") =>
        new(ProcessRunStatus.Completed, exitCode, stdout, stderr, TimeSpan.FromSeconds(2), false, false);

    private static void AssertPairs(List<string> arguments, string name, string expectedValue)
    {
        var index = arguments.IndexOf(name);
        Assert.True(index >= 0, $"Missing argument {name}.");
        Assert.True(index + 1 < arguments.Count);
        Assert.Equal(expectedValue, arguments[index + 1]);
    }

    private sealed class StubProcessRunner(
        Func<ProcessRunRequest, Action<ProcessOutputLine>?, ProcessRunResult> handler) : IProcessRunner
    {
        public ProcessRunRequest? LastRequest { get; private set; }

        public Task<ProcessRunResult> RunAsync(
            ProcessRunRequest request,
            CancellationToken cancellationToken = default) =>
            RunAsync(request, null, cancellationToken);

        public Task<ProcessRunResult> RunAsync(
            ProcessRunRequest request,
            Action<ProcessOutputLine>? onOutputLine,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(handler(request, onOutputLine));
        }
    }
}
