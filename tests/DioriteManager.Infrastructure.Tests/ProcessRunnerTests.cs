using System.Diagnostics;
using System.Text.Json;
using DioriteManager.Application.Processes;
using DioriteManager.Infrastructure.Processes;

namespace DioriteManager.Infrastructure.Tests;

public sealed class ProcessRunnerTests
{
    private readonly ProcessRunner _runner = new();

    [Fact]
    public async Task RunAsync_CapturesStdoutAndStderrConcurrently()
    {
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["streams", "1200"],
            Timeout: TimeSpan.FromSeconds(20)));

        Assert.Equal(ProcessRunStatus.Completed, result.Status);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("OUT 00000", result.StandardOutput);
        Assert.Contains("OUT 01199", result.StandardOutput);
        Assert.Contains("ERR 00000", result.StandardError);
        Assert.Contains("ERR 01199", result.StandardError);
        Assert.False(result.StandardOutputTruncated);
        Assert.False(result.StandardErrorTruncated);
    }

    [Fact]
    public async Task RunAsync_PreservesArgumentsWithoutShellInterpretation()
    {
        var expected = new[] { "hello world", "\"quoted\"", "a&b | c", "semi;colon", "--flag" };
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["echoargs", .. expected],
            Timeout: TimeSpan.FromSeconds(10)));

        Assert.Equal(0, result.ExitCode);
        var actual = JsonSerializer.Deserialize<string[]>(result.StandardOutput);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task RunAsync_ReturnsNonZeroExitAndCapturedError()
    {
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["exit", "7"],
            Timeout: TimeSpan.FromSeconds(10)));

        Assert.Equal(ProcessRunStatus.Completed, result.Status);
        Assert.Equal(7, result.ExitCode);
        Assert.Contains("before exit", result.StandardOutput);
        Assert.Contains("simulated stderr failure", result.StandardError);
    }

    [Fact]
    public async Task RunAsync_ReportsUnhandledProcessFailureAsNonZeroExit()
    {
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["crash"],
            Timeout: TimeSpan.FromSeconds(10)));

        Assert.Equal(99, result.ExitCode);
        Assert.Contains("simulated unhandled exception", result.StandardError);
    }

    [Fact]
    public async Task RunAsync_TimesOutAndKillsProcessTree()
    {
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["spawn-child-sleep"],
            Timeout: TimeSpan.FromMilliseconds(900)));

        Assert.Equal(ProcessRunStatus.TimedOut, result.Status);
        var childPidText = result.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).First();
        var childPid = int.Parse(childPidText);
        Assert.True(await WaitForProcessExitAsync(childPid, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task RunAsync_CancellationTerminatesProcessAndThrows()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _runner.RunAsync(
                new ProcessRunRequest(
                    FakeProcessLocator.ExecutablePath,
                    ["sleep", "30000"],
                    Timeout: TimeSpan.FromSeconds(10)),
                cancellation.Token));
    }

    [Fact]
    public async Task RunAsync_ReportsOutputLinesFromBothStreamsToCallback()
    {
        var lines = new System.Collections.Concurrent.ConcurrentBag<ProcessOutputLine>();
        var result = await _runner.RunAsync(
            new ProcessRunRequest(
                FakeProcessLocator.ExecutablePath,
                ["streams", "40"],
                Timeout: TimeSpan.FromSeconds(20)),
            line => lines.Add(line));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(40, lines.Count(line => line.Channel == ProcessOutputChannel.StandardOutput));
        Assert.Equal(40, lines.Count(line => line.Channel == ProcessOutputChannel.StandardError));
        Assert.Contains(lines, line => line.Channel == ProcessOutputChannel.StandardError && line.Text.Contains("ERR 00000"));
    }

    [Fact]
    public async Task RunAsync_ReportsCarriageReturnUpdatesSeparatelyFromCompleteLines()
    {
        var lines = new List<ProcessOutputLine>();
        var result = await _runner.RunAsync(
            new ProcessRunRequest(
                FakeProcessLocator.ExecutablePath,
                ["carriage-return"],
                Timeout: TimeSpan.FromSeconds(10)),
            lines.Add);

        Assert.Equal(0, result.ExitCode);
        Assert.Collection(
            lines,
            line => AssertLine(line, "progress 10%", isCarriageReturnUpdate: true),
            line => AssertLine(line, "progress 50%", isCarriageReturnUpdate: true),
            line => AssertLine(line, "progress 100%", isCarriageReturnUpdate: false),
            line => AssertLine(line, "line1", isCarriageReturnUpdate: false),
            line => AssertLine(line, "line2", isCarriageReturnUpdate: false),
            line => AssertLine(line, "tail 25%", isCarriageReturnUpdate: true),
            line => AssertLine(line, "tail 75%", isCarriageReturnUpdate: true));
    }

    [Fact]
    public async Task RunAsync_TruncatesOversizeOutputButStillDrainsProcess()
    {
        var result = await _runner.RunAsync(new ProcessRunRequest(
            FakeProcessLocator.ExecutablePath,
            ["noisy", "5000"],
            Timeout: TimeSpan.FromSeconds(10),
            MaxOutputCharacters: 100));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(100, result.StandardOutput.Length);
        Assert.True(result.StandardOutputTruncated);
    }

    private static async Task<bool> WaitForProcessExitAsync(int processId, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }

    private static void AssertLine(
        ProcessOutputLine line,
        string expectedText,
        bool isCarriageReturnUpdate)
    {
        Assert.Equal(ProcessOutputChannel.StandardOutput, line.Channel);
        Assert.Equal(expectedText, line.Text);
        Assert.Equal(isCarriageReturnUpdate, line.IsCarriageReturnUpdate);
    }
}
