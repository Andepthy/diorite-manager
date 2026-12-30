using System.Diagnostics;
using System.Text;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;
using DioriteManager.Infrastructure.TextProcessing;

namespace DioriteManager.Infrastructure.Tests;

public sealed class TextFileProcessingServiceTests : IDisposable
{
    private static readonly TranslationPostProcessingOptions ConversionOnly = new(false, false, true);
    private static readonly TranslationPostProcessingOptions SanitizeOnly = new(false, true, false);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "diorite-text-tests",
        Guid.NewGuid().ToString("N"));
    private readonly TextFileProcessingService _service = new(new OpenCcTraditionalToSimplifiedConverter());

    public TextFileProcessingServiceTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to clean up text processing test directory: {exception}");
        }
    }

    [Fact]
    public async Task ProcessAsync_ReadsUtf8WithoutBomAndPreservesEncodingOnSave()
    {
        var sourcePath = Path.Combine(_directory, "source.srt");
        await File.WriteAllBytesAsync(sourcePath, new UTF8Encoding(false).GetBytes("  軟體  \r\n"));

        var result = await _service.ProcessAsync(sourcePath, ConversionOnly, null);

        Assert.Equal("  软体  \r\n", result.ProcessedText);
        Assert.Equal(1, result.LineCount);
        Assert.Equal(1, result.ChangedLineCount);
        Assert.Equal("utf-8", result.EncodingName);
        Assert.False(result.EmitBom);

        var outputPath = Path.Combine(_directory, "output.srt");
        await _service.SaveAsync(outputPath, result.ProcessedText, result.EncodingName, result.EmitBom);

        var outputBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.Equal(new UTF8Encoding(false).GetBytes("  软体  \r\n"), outputBytes);
        Assert.Equal(new UTF8Encoding(false).GetBytes("  軟體  \r\n"), await File.ReadAllBytesAsync(sourcePath));
    }

    [Fact]
    public async Task ProcessAsync_PreservesUtf8Bom()
    {
        var sourcePath = Path.Combine(_directory, "bom.txt");
        var content = new UTF8Encoding(true).GetPreamble()
            .Concat(new UTF8Encoding(false).GetBytes("漢語\r\n"))
            .ToArray();
        await File.WriteAllBytesAsync(sourcePath, content);

        var result = await _service.ProcessAsync(sourcePath, ConversionOnly, null);

        Assert.Equal("utf-8", result.EncodingName);
        Assert.True(result.EmitBom);
        Assert.Equal("汉语\r\n", result.ProcessedText);

        var outputPath = Path.Combine(_directory, "bom-output.txt");
        await _service.SaveAsync(outputPath, result.ProcessedText, result.EncodingName, result.EmitBom);
        var outputBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, outputBytes.Take(3).ToArray());
    }

    [Fact]
    public async Task ProcessAsync_ReadsUtf16LittleEndianAndSavesWithBom()
    {
        var sourcePath = Path.Combine(_directory, "utf16.txt");
        await File.WriteAllTextAsync(sourcePath, "你好。 世界，\r\n", Encoding.Unicode);

        var result = await _service.ProcessAsync(sourcePath, SanitizeOnly, null);

        Assert.Equal("utf-16le", result.EncodingName);
        Assert.True(result.EmitBom);
        Assert.Equal("你好 世界\r\n", result.ProcessedText);

        var outputPath = Path.Combine(_directory, "utf16-output.txt");
        await _service.SaveAsync(outputPath, result.ProcessedText, result.EncodingName, result.EmitBom);
        var outputBytes = await File.ReadAllBytesAsync(outputPath);
        Assert.Equal(new byte[] { 0xFF, 0xFE }, outputBytes.Take(2).ToArray());
        Assert.Equal("你好 世界\r\n", Encoding.Unicode.GetString(outputBytes, 2, outputBytes.Length - 2));
    }

    [Fact]
    public async Task ProcessAsync_AppliesCustomReplacementsInOrder()
    {
        var sourcePath = Path.Combine(_directory, "replace.txt");
        await File.WriteAllTextAsync(sourcePath, "奥利弗和他妈的\r\n", new UTF8Encoding(false));

        var result = await _service.ProcessAsync(
            sourcePath,
            new TranslationPostProcessingOptions(true, false, false),
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("他妈的", string.Empty)
            ]);

        Assert.Equal("Oliver和\r\n", result.ProcessedText);
        Assert.Equal(1, result.ChangedLineCount);
    }

    [Fact]
    public async Task ProcessAsync_InvalidUtf8ThrowsInvalidDataException()
    {
        var sourcePath = Path.Combine(_directory, "invalid.txt");
        await File.WriteAllBytesAsync(sourcePath, [0xC3, 0x28, 0x0A]);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.ProcessAsync(sourcePath, ConversionOnly, null));
    }

    [Fact]
    public async Task ProcessAsync_BinaryContentThrowsInvalidDataException()
    {
        var sourcePath = Path.Combine(_directory, "binary.txt");
        await File.WriteAllBytesAsync(sourcePath, [0x41, 0x00, 0x42, 0x00]);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.ProcessAsync(sourcePath, ConversionOnly, null));
        Assert.Contains("二进制", exception.Message);
    }

    [Fact]
    public async Task ProcessAsync_FileOverSizeLimitThrowsInvalidDataException()
    {
        var sourcePath = Path.Combine(_directory, "large.txt");
        await using (var stream = File.Create(sourcePath))
        {
            stream.SetLength(TextFileProcessingService.MaxFileSizeBytes + 1);
        }

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.ProcessAsync(sourcePath, ConversionOnly, null));
        Assert.Contains("10 MB", exception.Message);
    }

    [Fact]
    public async Task ProcessAsync_MissingFileThrowsFileNotFoundException()
    {
        var sourcePath = Path.Combine(_directory, "missing.txt");

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _service.ProcessAsync(sourcePath, ConversionOnly, null));
    }

    [Fact]
    public async Task SaveInPlaceAsync_ReplacesSourceAndKeepsSingleBakBackup()
    {
        var sourcePath = Path.Combine(_directory, "source.txt");
        var utf8 = new UTF8Encoding(false);
        await File.WriteAllTextAsync(sourcePath, "舊內容\r\n", utf8);

        await _service.SaveInPlaceAsync(sourcePath, "新內容\r\n", "utf-8", emitBom: false);

        Assert.Equal("新內容\r\n", await File.ReadAllTextAsync(sourcePath, utf8));
        Assert.Equal("舊內容\r\n", await File.ReadAllTextAsync(sourcePath + ".bak", utf8));
        Assert.Single(Directory.GetFiles(_directory, "*.bak"));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        await _service.SaveInPlaceAsync(sourcePath, "再改\r\n", "utf-8", emitBom: false);

        Assert.Equal("再改\r\n", await File.ReadAllTextAsync(sourcePath, utf8));
        Assert.Equal("新內容\r\n", await File.ReadAllTextAsync(sourcePath + ".bak", utf8));
        Assert.Single(Directory.GetFiles(_directory, "*.bak"));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task SaveAsync_ReplacesExistingFileAndLeavesNoTemporaryFiles()
    {
        var outputPath = Path.Combine(_directory, "output.txt");
        await File.WriteAllTextAsync(outputPath, "旧内容", new UTF8Encoding(false));

        await _service.SaveAsync(outputPath, "新内容", "utf-8", emitBom: false);

        Assert.Equal("新内容", await File.ReadAllTextAsync(outputPath, new UTF8Encoding(false)));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
}
