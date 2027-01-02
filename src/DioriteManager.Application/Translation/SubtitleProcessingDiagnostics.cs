using DioriteManager.Application.Subtitles;

namespace DioriteManager.Application.Translation;

/// <summary>
/// Translation returned a timecode that differs from the source cue; the source
/// timecode is kept in the final subtitle.
/// </summary>
public sealed record SubtitleTimecodeMismatch(
    int CueIndex,
    TimeSpan SourceStart,
    TimeSpan SourceEnd,
    long? ReturnedStartMilliseconds,
    long? ReturnedEndMilliseconds);

public sealed record CharacterConversion(string From, string To, int Count);

/// <summary>
/// User-visible summary of subtitle processing details that may be written to the
/// job log. Custom text replacements and punctuation sanitizing are intentionally
/// not included.
/// </summary>
public sealed record SubtitleProcessingDiagnostics(
    IReadOnlyList<SubtitleTimecodeMismatch> TimecodeMismatches,
    IReadOnlyList<CharacterConversion> TraditionalConversions,
    bool TraditionalConversionChecked);

public sealed class SubtitleProcessingDiagnosticsCollector
{
    private readonly Dictionary<(string From, string To), int> _counts = [];
    private readonly List<(string From, string To)> _order = [];

    public bool TraditionalConversionChecked { get; set; }

    public void RecordTraditionalConversion(string before, string after)
    {
        if (string.IsNullOrEmpty(before) || before == after)
        {
            return;
        }

        foreach (var pair in DetectChangedCharacters(before, after))
        {
            if (!_counts.TryGetValue(pair, out var count))
            {
                _order.Add(pair);
            }

            _counts[pair] = count + 1;
        }
    }

    public SubtitleProcessingDiagnostics Build(IReadOnlyList<SubtitleTimecodeMismatch> timecodeMismatches)
    {
        var conversions = _order
            .Select(pair => new CharacterConversion(pair.From, pair.To, _counts[pair]))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.From, StringComparer.Ordinal)
            .ThenBy(item => item.To, StringComparer.Ordinal)
            .ToList();
        return new SubtitleProcessingDiagnostics(
            timecodeMismatches,
            conversions,
            TraditionalConversionChecked);
    }

    private static IEnumerable<(string From, string To)> DetectChangedCharacters(string before, string after)
    {
        var prefix = 0;
        var shortest = Math.Min(before.Length, after.Length);
        while (prefix < shortest && before[prefix] == after[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < shortest - prefix &&
               before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        var beforeMiddle = before.Substring(prefix, before.Length - prefix - suffix);
        var afterMiddle = after.Substring(prefix, after.Length - prefix - suffix);
        if (beforeMiddle.Length == 0 || afterMiddle.Length == 0)
        {
            yield break;
        }

        if (beforeMiddle.Length == afterMiddle.Length)
        {
            for (var index = 0; index < beforeMiddle.Length; index++)
            {
                if (beforeMiddle[index] != afterMiddle[index])
                {
                    yield return (beforeMiddle[index].ToString(), afterMiddle[index].ToString());
                }
            }

            yield break;
        }

        // Character-count-changing conversion (rare phrase mapping): align with LCS and
        // pair substitutions while skipping insertions / deletions.
        var beforeLength = beforeMiddle.Length;
        var afterLength = afterMiddle.Length;
        var table = new int[beforeLength + 1, afterLength + 1];
        for (var i = beforeLength - 1; i >= 0; i--)
        {
            for (var j = afterLength - 1; j >= 0; j--)
            {
                table[i, j] = beforeMiddle[i] == afterMiddle[j]
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        var bi = 0;
        var ai = 0;
        while (bi < beforeLength && ai < afterLength)
        {
            if (beforeMiddle[bi] == afterMiddle[ai])
            {
                bi++;
                ai++;
            }
            else if (table[bi + 1, ai] >= table[bi, ai + 1])
            {
                if (table[bi, ai + 1] > table[bi + 1, ai])
                {
                    ai++;
                }
                else
                {
                    yield return (beforeMiddle[bi].ToString(), afterMiddle[ai].ToString());
                    bi++;
                    ai++;
                }
            }
            else
            {
                ai++;
            }
        }
    }
}
