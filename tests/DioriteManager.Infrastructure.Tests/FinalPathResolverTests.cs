using DioriteManager.Infrastructure.FileSystem;

namespace DioriteManager.Infrastructure.Tests;

public sealed class FinalPathResolverTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"diorite-final-path-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task Resolve_ReturnsPhysicalPathThatCanStillBeReadWhileAWriterKeepsItOpen()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "日志 fixture.txt");
        await using var writer = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        await writer.WriteAsync("live log"u8.ToArray());
        await writer.FlushAsync();

        var resolved = FinalPathResolver.Resolve(path);

        Assert.True(Path.IsPathFullyQualified(resolved));
        Assert.False(resolved.StartsWith(@"\\?\", StringComparison.Ordinal));
        Assert.Equal(Path.GetFullPath(path), resolved, ignoreCase: true);
        Assert.True(File.Exists(resolved));
        await using var reader = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var streamReader = new StreamReader(reader);
        Assert.Equal("live log", await streamReader.ReadToEndAsync());
    }

    [Fact]
    public void Resolve_ThrowsForMissingFileAndBlankPath()
    {
        Directory.CreateDirectory(_directory);
        Assert.Throws<FileNotFoundException>(
            () => FinalPathResolver.Resolve(Path.Combine(_directory, "missing.log")));
        Assert.Throws<ArgumentException>(() => FinalPathResolver.Resolve(" "));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
