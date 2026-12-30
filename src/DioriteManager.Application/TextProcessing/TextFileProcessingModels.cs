using DioriteManager.Application.Settings;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.TextProcessing;

/// <summary>Outcome of reading and post-processing one text file.</summary>
public sealed record TextFileProcessingResult(
    string ProcessedText,
    int LineCount,
    int ChangedLineCount,
    string EncodingName,
    bool EmitBom);

/// <summary>
/// Reads text or subtitle files from disk, applies the manual post-processing
/// options and writes the processed result without touching the source file.
/// </summary>
public interface ITextFileProcessingService
{
    Task<TextFileProcessingResult> ProcessAsync(
        string sourcePath,
        TranslationPostProcessingOptions options,
        IReadOnlyList<TextReplacementRule>? customRules,
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        string outputPath,
        string processedText,
        string encodingName,
        bool emitBom,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Backs up the current source file to "{sourcePath}.bak" (replacing any
    /// previous backup) and replaces the source with the processed text.
    /// </summary>
    Task SaveInPlaceAsync(
        string sourcePath,
        string processedText,
        string encodingName,
        bool emitBom,
        CancellationToken cancellationToken = default);
}
