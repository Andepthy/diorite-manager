using System.Text;
using DioriteManager.Application.Jobs;

namespace DioriteManager.Infrastructure.Logging;

public sealed class FileJobLogReader : IJobLogReader
{
    private const int BufferSize = 8192;

    public async Task<JobLogReadResult> ReadTailAsync(
        string logPath,
        int maxCharacters = 200_000,
        CancellationToken cancellationToken = default)
    {
        if (maxCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        }

        if (string.IsNullOrWhiteSpace(logPath) || !Path.IsPathFullyQualified(logPath))
        {
            return new JobLogReadResult(false, false, string.Empty, false, "日志路径无效。");
        }

        if (!File.Exists(logPath))
        {
            return new JobLogReadResult(
                false,
                true,
                string.Empty,
                false,
                "日志文件不存在或已被移除。");
        }

        try
        {
            await using var stream = new FileStream(
                logPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var reader = new StreamReader(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                detectEncodingFromByteOrderMarks: true);

            var tail = new StringBuilder(Math.Min(maxCharacters, BufferSize));
            var buffer = new char[BufferSize];
            var truncated = false;
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                tail.Append(buffer, 0, read);
                if (tail.Length > maxCharacters)
                {
                    tail.Remove(0, tail.Length - maxCharacters);
                    truncated = true;
                }
            }

            var text = tail.ToString();
            if (truncated)
            {
                text = $"…（仅显示末尾 {maxCharacters:N0} 个字符）…{Environment.NewLine}{text}";
            }

            return new JobLogReadResult(true, false, text, truncated, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new JobLogReadResult(false, false, string.Empty, false, $"读取任务日志失败：{exception.Message}");
        }
    }
}
