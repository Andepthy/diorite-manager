using System.Text;
using DioriteManager.Infrastructure.Logging;

namespace DioriteManager.Infrastructure.Tests;

public sealed class JobLogReaderTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.GetTempPath() + Path.DirectorySeparatorChar +
        $"diorite-log-reader-tests-{Guid.NewGuid():N}";

    [Fact]
    public async Task ReadTailAsync_ReturnsOnlyBoundedTailAndExplainsTruncation()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "tail.log");
        await File.WriteAllTextAsync(path, "0123456789", new UTF8Encoding(false));
        var reader = new FileJobLogReader();

        var result = await reader.ReadTailAsync(path, maxCharacters: 4);

        Assert.True(result.IsSuccess);
        Assert.True(result.IsTruncated);
        Assert.Equal("…（仅显示末尾 4 个字符）…\r\n6789".Replace("\r\n", Environment.NewLine), result.Text);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task ReadTailAsync_ReadsUtf8WhileAWriterKeepsTheLogOpen()
    {
        Directory.CreateDirectory(_tempDirectory);
        var path = Path.Combine(_tempDirectory, "shared.log");
        await using var writerStream = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        await using var writer = new StreamWriter(writerStream, new UTF8Encoding(false));
        await writer.WriteLineAsync("第一行 · 中文输出");
        await writer.FlushAsync();
        var reader = new FileJobLogReader();

        var result = await reader.ReadTailAsync(path);
        await writer.WriteLineAsync("第二行 · 追加");
        await writer.FlushAsync();
        var appended = await reader.ReadTailAsync(path);

        Assert.True(result.IsSuccess);
        Assert.Contains("第一行 · 中文输出", result.Text);
        Assert.True(appended.IsSuccess);
        Assert.Contains("第二行 · 追加", appended.Text);
    }

    [Fact]
    public async Task ReadTailAsync_ReportsMissingInvalidAndUnreadableFilesWithoutThrowing()
    {
        Directory.CreateDirectory(_tempDirectory);
        var reader = new FileJobLogReader();
        var missingPath = Path.Combine(_tempDirectory, "missing.log");
        var missing = await reader.ReadTailAsync(missingPath);
        Assert.False(missing.IsSuccess);
        Assert.True(missing.IsMissing);
        Assert.Contains("不存在", missing.ErrorMessage);

        var invalid = await reader.ReadTailAsync("relative.log");
        Assert.False(invalid.IsSuccess);
        Assert.False(invalid.IsMissing);
        Assert.Contains("路径无效", invalid.ErrorMessage);

        var lockedPath = Path.Combine(_tempDirectory, "locked.log");
        await File.WriteAllTextAsync(lockedPath, "fixture");
        await using var exclusive = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var locked = await reader.ReadTailAsync(lockedPath);
        Assert.False(locked.IsSuccess);
        Assert.False(locked.IsMissing);
        Assert.Contains("读取任务日志失败", locked.ErrorMessage);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => reader.ReadTailAsync(missingPath, maxCharacters: 0));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
