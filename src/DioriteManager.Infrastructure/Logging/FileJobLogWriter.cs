using System.Text;
using DioriteManager.Application.Jobs;

namespace DioriteManager.Infrastructure.Logging;

public sealed class FileJobLogWriter : IJobLogWriter
{
    private readonly string _logDirectory;

    public FileJobLogWriter(string appDataDirectory)
    {
        _logDirectory = Path.Combine(appDataDirectory, "logs", "jobs");
    }

    public string GetLogPath(Guid jobId) => Path.Combine(_logDirectory, jobId.ToString("N") + ".log");

    public string GetStepLogPath(Guid jobId, Guid stepId) =>
        Path.Combine(_logDirectory, jobId.ToString("N"), stepId.ToString("N") + ".log");

    public async Task AppendAsync(string logPath, string content, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(logPath))
        {
            throw new ArgumentException("任务日志路径必须是绝对路径。", nameof(logPath));
        }

        var directory = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.AppendAllTextAsync(logPath, content, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
    }
}
