using System.Diagnostics;
using System.Text;
using DioriteManager.Application.Settings;
using DioriteManager.Application.TextProcessing;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Infrastructure.TextProcessing;

/// <summary>
/// File-system implementation for manual text post-processing. Preserves the source
/// encoding and BOM, applies line transformations off the caller thread, and writes
/// output through a temporary file before replacing the destination.
/// </summary>
public sealed class TextFileProcessingService : ITextFileProcessingService
{
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;

    private const string Utf8EncodingName = "utf-8";
    private const string Utf16LeEncodingName = "utf-16le";
    private const string Utf16BeEncodingName = "utf-16be";

    private readonly TextFilePostProcessor _postProcessor;

    public TextFileProcessingService(ITraditionalToSimplifiedConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        _postProcessor = new TextFilePostProcessor(new ChineseSubtitlePostProcessor(converter));
    }

    public async Task<TextFileProcessingResult> ProcessAsync(
        string sourcePath,
        TranslationPostProcessingOptions options,
        IReadOnlyList<TextReplacementRule>? customRules,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(options);

        var fileInfo = new FileInfo(sourcePath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("找不到要处理的文件。", sourcePath);
        }

        if (fileInfo.Length > MaxFileSizeBytes)
        {
            throw new InvalidDataException(
                $"文件大小超过 {MaxFileSizeBytes / (1024 * 1024)} MB，请拆分后再处理。");
        }

        var bytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var decoded = Decode(bytes);
        if (decoded.Text.Contains('\0'))
        {
            throw new InvalidDataException("文件包含二进制内容，无法作为文本处理。");
        }

        var processed = await Task.Run(
                () => _postProcessor.Process(decoded.Text, options, customRules),
                cancellationToken)
            .ConfigureAwait(false);

        return new TextFileProcessingResult(
            processed.Text,
            processed.LineCount,
            processed.ChangedLineCount,
            decoded.EncodingName,
            decoded.EmitBom);
    }

    public async Task SaveAsync(
        string outputPath,
        string processedText,
        string encodingName,
        bool emitBom,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(processedText);

        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("无法确定输出文件所在目录。");
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var encoding = CreateWriteEncoding(encodingName, emitBom);

        try
        {
            await File.WriteAllTextAsync(tempPath, processedText, encoding, cancellationToken)
                .ConfigureAwait(false);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            DeleteTempFile(tempPath);
        }
    }

    private static void DeleteTempFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException exception)
        {
            Debug.WriteLine($"Unable to delete temporary text file: {exception}");
        }
        catch (UnauthorizedAccessException exception)
        {
            Debug.WriteLine($"Unable to delete temporary text file: {exception}");
        }
    }

    public async Task SaveInPlaceAsync(
        string sourcePath,
        string processedText,
        string encodingName,
        bool emitBom,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(processedText);

        var fullSourcePath = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSourcePath))
        {
            throw new FileNotFoundException("找不到要处理的文件。", fullSourcePath);
        }

        var directory = Path.GetDirectoryName(fullSourcePath)
            ?? throw new InvalidOperationException("无法确定源文件所在目录。");
        var backupPath = $"{fullSourcePath}.bak";
        var backupTempPath = Path.Combine(directory, $".{Path.GetFileName(backupPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.Copy(fullSourcePath, backupTempPath, overwrite: true);
            File.Move(backupTempPath, backupPath, overwrite: true);
        }
        finally
        {
            DeleteTempFile(backupTempPath);
        }

        await SaveAsync(fullSourcePath, processedText, encodingName, emitBom, cancellationToken)
            .ConfigureAwait(false);
    }

    private static (string Text, string EncodingName, bool EmitBom) Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return (DecodeStrict(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), bytes, 3),
                Utf8EncodingName,
                true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return (DecodeStrict(new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), bytes, 2),
                Utf16LeEncodingName,
                true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return (DecodeStrict(new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), bytes, 2),
                Utf16BeEncodingName,
                true);
        }

        return (DecodeStrict(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), bytes, 0),
            Utf8EncodingName,
            false);
    }

    private static string DecodeStrict(Encoding encoding, byte[] bytes, int preambleLength)
    {
        try
        {
            return encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("文件不是有效的 UTF-8 或 UTF-16 文本。", exception);
        }
    }

    private static Encoding CreateWriteEncoding(string encodingName, bool emitBom) => encodingName switch
    {
        Utf8EncodingName => new UTF8Encoding(encoderShouldEmitUTF8Identifier: emitBom),
        Utf16LeEncodingName => new UnicodeEncoding(bigEndian: false, byteOrderMark: emitBom),
        Utf16BeEncodingName => new UnicodeEncoding(bigEndian: true, byteOrderMark: emitBom),
        _ => throw new ArgumentException($"不支持的文本编码：{encodingName}", nameof(encodingName))
    };
}
