using DioriteManager.Infrastructure.Logging;

namespace DioriteManager.Infrastructure.Tests;

public sealed class JobLogWriterTests : IDisposable
{
    private readonly string _appDataDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-log-writer-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task DeleteJobLogsAsync_RemovesTaskLogAndLegacyStepDirectoryAndIsIdempotent()
    {
        var writer = new FileJobLogWriter(_appDataDirectory);
        var jobId = Guid.NewGuid();
        var otherJobId = Guid.NewGuid();
        var jobLog = writer.GetLogPath(jobId);
        var legacyStepLog = LegacyStepLogPath(jobId, Guid.NewGuid());
        var orphanedLegacyStepLog = LegacyStepLogPath(jobId, Guid.NewGuid());
        var otherJobLog = writer.GetLogPath(otherJobId);
        var otherLegacyStepLog = LegacyStepLogPath(otherJobId, Guid.NewGuid());
        await writer.AppendAsync(jobLog, "task log");
        await writer.AppendAsync(legacyStepLog, "legacy step log");
        await writer.AppendAsync(orphanedLegacyStepLog, "orphaned legacy step log");
        await writer.AppendAsync(otherJobLog, "other task log");
        await writer.AppendAsync(otherLegacyStepLog, "other legacy step log");
        var unrelatedFile = Path.Combine(_appDataDirectory, "logs", "jobs", "unrelated.log");
        await File.WriteAllTextAsync(unrelatedFile, "keep");

        var first = await writer.DeleteJobLogsAsync(jobId);

        Assert.True(first.IsSuccess);
        Assert.False(File.Exists(jobLog));
        Assert.False(File.Exists(legacyStepLog));
        Assert.False(File.Exists(orphanedLegacyStepLog));
        Assert.False(Directory.Exists(Path.GetDirectoryName(legacyStepLog)));
        Assert.True(File.Exists(otherJobLog));
        Assert.True(File.Exists(otherLegacyStepLog));
        Assert.True(File.Exists(unrelatedFile));

        var second = await writer.DeleteJobLogsAsync(jobId);
        Assert.True(second.IsSuccess);
        Assert.True(File.Exists(otherJobLog));
    }

    [Fact]
    public async Task DeleteJobLogsAsync_WhenLogIsLocked_ReportsFailureAndKeepsFileForRetry()
    {
        var writer = new FileJobLogWriter(_appDataDirectory);
        var jobId = Guid.NewGuid();
        var jobLog = writer.GetLogPath(jobId);
        var legacyStepLog = LegacyStepLogPath(jobId, Guid.NewGuid());
        await writer.AppendAsync(jobLog, "task log");
        await writer.AppendAsync(legacyStepLog, "legacy step log");

        await using (var locked = new FileStream(jobLog, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await writer.DeleteJobLogsAsync(jobId);

            Assert.False(result.IsSuccess);
            Assert.Contains("无法删除日志文件", result.ErrorMessage);
            Assert.True(File.Exists(jobLog));
            Assert.True(File.Exists(legacyStepLog));
        }

        var retried = await writer.DeleteJobLogsAsync(jobId);
        Assert.True(retried.IsSuccess);
        Assert.False(File.Exists(jobLog));
        Assert.False(File.Exists(legacyStepLog));
    }

    public void Dispose()
    {
        if (Directory.Exists(_appDataDirectory))
        {
            Directory.Delete(_appDataDirectory, recursive: true);
        }
    }

    private string LegacyStepLogPath(Guid jobId, Guid stepId) =>
        Path.Combine(_appDataDirectory, "logs", "jobs", jobId.ToString("N"), stepId.ToString("N") + ".log");
}
