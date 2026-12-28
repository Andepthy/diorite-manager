using DioriteManager.Application.Processes;
using DioriteManager.Application.Transcription;
using DioriteManager.Infrastructure.Transcription;

namespace DioriteManager.Infrastructure.Tests;

public sealed class FasterWhisperAdapterTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-faster-whisper-tests-{Guid.NewGuid():N}");

    private string VideoPath => Path.Combine(_directory, "Video [video-job].mp4");

    private string OutputDirectory => Path.Combine(_directory, "output");

    private string ExecutablePath => Path.Combine(_directory, "faster-whisper-xxl.exe");

    private string ExpectedSrtPath => Path.Combine(OutputDirectory, "Video [video-job].srt");

    public FasterWhisperAdapterTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(VideoPath, "video fixture");
        File.WriteAllText(ExecutablePath, string.Empty);
    }

    [Fact]
    public void BuildArguments_UsesWorkflowDefaultsWithBatchedBeforeBeamSize()
    {
        var arguments = FasterWhisperAdapter.BuildArguments(Request(useBatched: true)).ToList();

        Assert.Equal(VideoPath, arguments[0]);
        AssertPairs(arguments, "--model", "large-v3-turbo");
        AssertPairs(arguments, "--device", "cuda");
        AssertPairs(arguments, "--compute_type", "float16");
        AssertPairs(arguments, "--language", "en");
        AssertPairs(arguments, "--task", "transcribe");
        AssertPairs(arguments, "--vad_filter", "true");
        AssertPairs(arguments, "--vad_method", "silero_v5_fw");
        AssertPairs(arguments, "--beam_size", "5");
        AssertPairs(arguments, "--best_of", "5");
        AssertPairs(arguments, "--temperature", "0");
        AssertPairs(arguments, "--condition_on_previous_text", "true");
        AssertPairs(arguments, "--output_format", "srt");
        AssertPairs(arguments, "--output_dir", OutputDirectory);
        Assert.Contains("--sentence", arguments);
        Assert.Contains("--print_progress", arguments);
        Assert.Contains("--beep_off", arguments);
        Assert.True(arguments.IndexOf("--batched") >= 0);
        Assert.True(arguments.IndexOf("--batched") < arguments.IndexOf("--beam_size"));
    }

    [Fact]
    public void BuildArguments_SequentialAndVadOffProduceExpectedFlags()
    {
        var arguments = FasterWhisperAdapter.BuildArguments(
            Request(useBatched: false, vadFilter: false));

        Assert.DoesNotContain("--batched", arguments);
        AssertPairs(arguments.ToList(), "--vad_filter", "false");
    }

    [Fact]
    public void BuildArguments_UsesSelectedModelAndLanguageAndOmitsEmptyLanguage()
    {
        var custom = FasterWhisperAdapter.BuildArguments(
            Request(model: "small.en", language: "Chinese")).ToList();
        AssertPairs(custom, "--model", "small.en");
        AssertPairs(custom, "--language", "Chinese");

        var autoDetect = FasterWhisperAdapter.BuildArguments(
            Request(model: "large-v3", language: "  ")).ToList();
        AssertPairs(autoDetect, "--model", "large-v3");
        Assert.DoesNotContain("--language", autoDetect);
    }

    [Fact]
    public async Task TranscribeAsync_AcceptsKnownCrashWhenNonEmptySrtExists()
    {
        var runner = new StubProcessRunner((request, _) =>
        {
            File.WriteAllText(ExpectedSrtPath, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");
            return Result(FasterWhisperAdapter.KnownCrashOnExitCode, "stdout line", "stderr line");
        });
        var adapter = new FasterWhisperAdapter(runner);

        var result = await adapter.TranscribeAsync(Request());

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(FasterWhisperAdapter.KnownCrashOnExitCode, result.ExitCode);
        Assert.Contains("0xC0000409", result.WarningMessage);
        Assert.Equal(ExpectedSrtPath, result.OutputPath);
        Assert.Equal(OutputDirectory, runner.LastRequest!.WorkingDirectory);
        Assert.Contains("--batched", runner.LastRequest.Arguments);
    }

    [Fact]
    public async Task TranscribeAsync_FailsWhenSrtIsMissingEvenWithZeroExit()
    {
        var adapter = new FasterWhisperAdapter(new StubProcessRunner((_, _) => Result(0)));

        var result = await adapter.TranscribeAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Contains("没有生成 SRT", result.ErrorMessage);
        Assert.Null(result.OutputPath);
    }

    [Fact]
    public async Task TranscribeAsync_FailsForUnexpectedNonzeroExitEvenWhenSrtExists()
    {
        var runner = new StubProcessRunner((_, _) =>
        {
            File.WriteAllText(ExpectedSrtPath, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");
            return Result(3, string.Empty, "Decoder failed");
        });
        var adapter = new FasterWhisperAdapter(runner);

        var result = await adapter.TranscribeAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("转录失败", result.ErrorMessage);
        Assert.Contains("Decoder failed", result.ErrorMessage);
        Assert.Equal(ExpectedSrtPath, result.OutputPath);
    }

    [Fact]
    public async Task TranscribeAsync_ReportsTimeoutAndForwardsStreamedLines()
    {
        var lines = new List<ProcessOutputLine>();
        var runner = new StubProcessRunner((_, onOutput) =>
        {
            onOutput?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardOutput, "[info] loading model"));
            return new ProcessRunResult(
                ProcessRunStatus.TimedOut,
                null,
                string.Empty,
                string.Empty,
                TimeSpan.FromSeconds(1),
                false,
                false);
        });
        var adapter = new FasterWhisperAdapter(runner);

        var result = await adapter.TranscribeAsync(Request(), lines.Add);

        Assert.False(result.IsSuccess);
        Assert.Contains("超时", result.ErrorMessage);
        Assert.Contains(lines, line => line.Text.Contains("loading model"));
    }

    [Fact]
    public void ResolveExecutable_RejectsRelativeAndMissingConfiguredPaths()
    {
        Assert.Throws<InvalidOperationException>(() =>
            FasterWhisperExecutable.Resolve("faster-whisper-xxl.exe"));
        Assert.Throws<FileNotFoundException>(() =>
            FasterWhisperExecutable.Resolve(Path.Combine(_directory, "missing.exe")));
        Assert.Equal(Path.GetFullPath(ExecutablePath), FasterWhisperExecutable.Resolve(ExecutablePath));
    }

    private FasterWhisperTranscriptionRequest Request(
        bool useBatched = true,
        bool vadFilter = true,
        string model = "large-v3-turbo",
        string language = "en") =>
        new(VideoPath, OutputDirectory, ExecutablePath, vadFilter, useBatched, model, language);

    private static ProcessRunResult Result(int exitCode, string stdout = "", string stderr = "") =>
        new(ProcessRunStatus.Completed, exitCode, stdout, stderr, TimeSpan.FromSeconds(2), false, false);

    private static void AssertPairs(List<string> arguments, string name, string expectedValue)
    {
        var index = arguments.IndexOf(name);
        Assert.True(index >= 0, $"Missing argument {name}.");
        Assert.True(index + 1 < arguments.Count);
        Assert.Equal(expectedValue, arguments[index + 1]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class StubProcessRunner(
        Func<ProcessRunRequest, Action<ProcessOutputLine>?, ProcessRunResult> handler) : IProcessRunner
    {
        public ProcessRunRequest? LastRequest { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(handler(request, null));
        }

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
