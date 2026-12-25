using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DioriteManager.Application.Processes;

namespace DioriteManager.Infrastructure.Processes;

/// <summary>
/// Single boundary for starting local tools without a shell, draining both output
/// streams concurrently, and terminating the whole process tree on cancellation.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxReportedLineLength = 8192;

    public async Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync(request, onOutputLine: null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProcessRunResult> RunAsync(
        ProcessRunRequest request,
        Action<ProcessOutputLine>? onOutputLine,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Arguments);

        if (string.IsNullOrWhiteSpace(request.FileName) || !Path.IsPathFullyQualified(request.FileName))
        {
            throw new ArgumentException("可执行文件路径必须是绝对路径。", nameof(request));
        }

        if (!File.Exists(request.FileName))
        {
            throw new FileNotFoundException("找不到要启动的可执行文件。", request.FileName);
        }

        if (request.MaxOutputCharacters <= 0 || request.MaxErrorCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "输出上限必须大于零。");
        }

        if (request.Timeout is { } configuredTimeout && configuredTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "超时时间必须大于零。");
        }

        var workingDirectory = request.WorkingDirectory ?? Environment.CurrentDirectory;
        if (!Path.IsPathFullyQualified(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            throw new DirectoryNotFoundException($"工作目录不存在：{workingDirectory}");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (request.EnvironmentVariables is not null)
        {
            foreach (var (name, value) in request.EnvironmentVariables)
            {
                startInfo.Environment[name] = value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("进程未能启动。");
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"无法启动进程“{Path.GetFileName(request.FileName)}”：{exception.Message}",
                exception);
        }

        var outputTask = ReadLimitedAsync(
            process.StandardOutput,
            request.MaxOutputCharacters,
            onOutputLine is null
                ? null
                : (line, isCarriageReturnUpdate) => onOutputLine(new ProcessOutputLine(
                    ProcessOutputChannel.StandardOutput,
                    line,
                    isCarriageReturnUpdate)));
        var errorTask = ReadLimitedAsync(
            process.StandardError,
            request.MaxErrorCharacters,
            onOutputLine is null
                ? null
                : (line, isCarriageReturnUpdate) => onOutputLine(new ProcessOutputLine(
                    ProcessOutputChannel.StandardError,
                    line,
                    isCarriageReturnUpdate)));
        using var timeoutSource = request.Timeout is null ? null : new CancellationTokenSource();
        if (timeoutSource is not null)
        {
            timeoutSource.CancelAfter(request.Timeout!.Value);
        }

        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutSource?.Token ?? CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var cancelledOutput = await outputTask.ConfigureAwait(false);
            var cancelledError = await errorTask.ConfigureAwait(false);
            stopwatch.Stop();

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("进程执行已取消。", cancellationToken);
            }

            return new ProcessRunResult(
                ProcessRunStatus.TimedOut,
                null,
                cancelledOutput.Text,
                cancelledError.Text,
                stopwatch.Elapsed,
                cancelledOutput.Truncated,
                cancelledError.Truncated);
        }

        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        stopwatch.Stop();

        return new ProcessRunResult(
            ProcessRunStatus.Completed,
            process.ExitCode,
            output.Text,
            error.Text,
            stopwatch.Elapsed,
            output.Truncated,
            error.Truncated);
    }

    private static async Task<StreamReadResult> ReadLimitedAsync(
        StreamReader reader,
        int limit,
        Action<string, bool>? onLine = null)
    {
        var builder = new StringBuilder(Math.Min(limit, 4096));
        var buffer = new char[4096];
        var truncated = false;
        var lineBuilder = new StringBuilder();
        var lineTruncated = false;
        var pendingCarriageReturn = false;

        void EmitCurrentLine(bool isCarriageReturnUpdate)
        {
            if (lineBuilder.Length == 0 && !lineTruncated)
            {
                return;
            }

            onLine?.Invoke(lineBuilder.ToString(), isCarriageReturnUpdate);
            lineBuilder.Clear();
            lineTruncated = false;
        }

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var remaining = limit - builder.Length;
            if (remaining > 0)
            {
                var take = Math.Min(remaining, read);
                builder.Append(buffer, 0, take);
                if (take < read)
                {
                    truncated = true;
                }
            }
            else
            {
                truncated = true;
            }

            if (onLine is null)
            {
                continue;
            }

            for (var index = 0; index < read; index++)
            {
                var character = buffer[index];

                if (pendingCarriageReturn)
                {
                    pendingCarriageReturn = false;
                    if (character == '\n')
                    {
                        // A CRLF pair is one normal line ending, not an in-place update.
                        EmitCurrentLine(isCarriageReturnUpdate: false);
                        continue;
                    }

                    // A lone CR returns to the start of the current line. Emit the
                    // text before it as an update so progress parsing stays live,
                    // while log writers can replace it with the final line later.
                    EmitCurrentLine(isCarriageReturnUpdate: true);
                }

                if (character == '\r')
                {
                    pendingCarriageReturn = true;
                    continue;
                }

                if (character == '\n')
                {
                    EmitCurrentLine(isCarriageReturnUpdate: false);
                    continue;
                }

                if (lineBuilder.Length < MaxReportedLineLength)
                {
                    lineBuilder.Append(character);
                }
                else
                {
                    lineTruncated = true;
                }
            }
        }

        if (onLine is not null)
        {
            if (pendingCarriageReturn)
            {
                EmitCurrentLine(isCarriageReturnUpdate: true);
            }
            else
            {
                EmitCurrentLine(isCarriageReturnUpdate: false);
            }
        }

        return new StreamReadResult(builder.ToString(), truncated);
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the cancellation check and the kill call.
        }
    }

    private sealed record StreamReadResult(string Text, bool Truncated);
}
