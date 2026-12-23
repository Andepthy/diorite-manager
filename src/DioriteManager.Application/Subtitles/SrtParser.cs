using System.Globalization;
using System.Text.RegularExpressions;

namespace DioriteManager.Application.Subtitles;

public sealed record SubtitleCue(int Index, TimeSpan Start, TimeSpan End, string Text);

public sealed record SubtitleDocument(IReadOnlyList<SubtitleCue> Cues);

/// <summary>
/// Parses the SRT structure needed for a read-only subtitle preview. It validates cue
/// order, time ranges and non-empty text while preserving each cue's source number.
/// </summary>
public static partial class SrtParser
{
    [GeneratedRegex(
        @"^\s*(?<sh>\d{1,3}):(?<sm>\d{2}):(?<ss>\d{2})[,.](?<sf>\d{3})\s*-->\s*(?<eh>\d{1,3}):(?<em>\d{2}):(?<es>\d{2})[,.](?<ef>\d{3})(?:\s.*)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex TimeCodeRegex();

    public static SubtitleDocument Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidDataException("字幕文件为空。");
        }

        var normalized = content.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var blocks = Regex.Split(normalized, @"\n[ \t]*\n+");
        var cues = new List<SubtitleCue>(blocks.Length);
        var previousIndex = 0;
        for (var blockIndex = 0; blockIndex < blocks.Length; blockIndex++)
        {
            var lines = blocks[blockIndex].Split('\n');
            if (lines.Length < 3)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块缺少序号、时间或正文。");
            }

            if (!int.TryParse(lines[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index <= 0 || index <= previousIndex)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块的序号无效或未递增。");
            }

            var timing = TimeCodeRegex().Match(lines[1].Trim());
            if (!timing.Success)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块的时间码无效。");
            }

            var start = ToTimeSpan(timing, "s");
            var end = ToTimeSpan(timing, "e");
            if (end <= start)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块的结束时间必须晚于开始时间。");
            }

            var text = string.Join("\n", lines.Skip(2)).Trim();
            if (text.Length == 0)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块没有文本。");
            }

            cues.Add(new SubtitleCue(index, start, end, text));
            previousIndex = index;
        }

        return cues.Count == 0
            ? throw new InvalidDataException("字幕文件不包含可预览的字幕块。")
            : new SubtitleDocument(cues);
    }

    private static TimeSpan ToTimeSpan(Match match, string prefix)
    {
        var hours = int.Parse(match.Groups[prefix + "h"].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[prefix + "m"].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[prefix + "s"].Value, CultureInfo.InvariantCulture);
        var milliseconds = int.Parse(match.Groups[prefix + "f"].Value, CultureInfo.InvariantCulture);
        if (minutes >= 60 || seconds >= 60)
        {
            throw new InvalidDataException("字幕时间码的分钟或秒超出 0–59 范围。");
        }

        return new TimeSpan(0, hours, minutes, seconds, milliseconds);
    }
}
