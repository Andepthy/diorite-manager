using DioriteManager.Application.Settings;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.TextProcessing;

/// <summary>Result of post-processing a text document while preserving its line structure.</summary>
public sealed record TextPostProcessResult(string Text, int LineCount, int ChangedLineCount);

/// <summary>
/// Applies the Chinese subtitle post-processing steps to a whole text document.
/// Unlike the per-cue subtitle processor this keeps empty lines, line endings and
/// trailing newlines intact, because the input may be a subtitle or plain text file.
/// </summary>
public sealed class TextFilePostProcessor(ChineseSubtitlePostProcessor lineProcessor)
{
    public TextPostProcessResult Process(
        string text,
        TranslationPostProcessingOptions options,
        IReadOnlyList<TextReplacementRule>? customRules = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);

        if (text.Length == 0 || !options.IsEnabled)
        {
            return new TextPostProcessResult(text, CountLines(text), 0);
        }

        var builder = new System.Text.StringBuilder(text.Length);
        var lineCount = 0;
        var changedLineCount = 0;
        var index = 0;
        while (index < text.Length)
        {
            var lineStart = index;
            while (index < text.Length && text[index] != '\r' && text[index] != '\n')
            {
                index++;
            }

            var line = text[lineStart..index];
            var newlineStart = index;
            if (index < text.Length)
            {
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index += 2;
                }
                else
                {
                    index++;
                }
            }

            var transformed = lineProcessor.TransformLine(line, options, customRules, trimResult: false);
            if (!string.Equals(transformed, line, StringComparison.Ordinal))
            {
                changedLineCount++;
            }

            builder.Append(transformed);
            if (index > newlineStart)
            {
                builder.Append(text, newlineStart, index - newlineStart);
            }

            lineCount++;
        }

        return new TextPostProcessResult(builder.ToString(), lineCount, changedLineCount);
    }

    private static int CountLines(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var lines = 1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                lines++;
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
            }
            else if (text[index] == '\n')
            {
                lines++;
            }
        }

        // A trailing line break terminates the final line instead of adding another one.
        if (text[^1] is '\r' or '\n')
        {
            lines--;
        }

        return lines;
    }
}
