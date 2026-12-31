using System.Globalization;
using System.Text.RegularExpressions;

namespace DioriteManager.Application.Transcription;

/// <summary>
/// Parsed progress of a faster-whisper-xxl transcription run.
/// </summary>
public sealed record FasterWhisperTranscriptionProgress(double Percent, string? EtaText);

/// <summary>
/// Parses faster-whisper-xxl <c>--print_progress</c> lines such as
/// <c>" 45% | 2046/4564 | 01:52&lt;&lt;02:18 | 18.13 audio seconds/s"</c>
/// into percentage and remaining-time text. Unrecognized or out-of-range
/// lines are ignored so the UI can keep its indeterminate state.
/// </summary>
public static partial class FasterWhisperProgressParser
{
    public static bool TryParse(string? line, out FasterWhisperTranscriptionProgress progress)
    {
        progress = new FasterWhisperTranscriptionProgress(0, null);
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = ProgressRegex().Match(line);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) ||
            percent is < 0 or > 100)
        {
            return false;
        }

        var eta = match.Groups[2].Value;
        progress = new FasterWhisperTranscriptionProgress(percent, eta);
        return true;
    }

    // 45% | 2046/4564 | elapsed<<remaining | speed
    [GeneratedRegex(@"(\d{1,3})\s*%\s*\|\s*\d+\s*/\s*\d+\s*\|[^|]*<<\s*(\d+(?::\d{2}){1,2})\s*\|")]
    private static partial Regex ProgressRegex();
}
