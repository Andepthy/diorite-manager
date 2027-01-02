using System.Globalization;
using System.Text.RegularExpressions;

namespace DioriteManager.Application.Subtitles;

public sealed record SubtitleCue(int Index, TimeSpan Start, TimeSpan End, string Text);

public sealed record SubtitleDocument(IReadOnlyList<SubtitleCue> Cues);

public sealed record SrtTimelineAdjustment(
    int CueIndex,
    TimeSpan OriginalStart,
    TimeSpan OriginalEnd,
    TimeSpan? NewStart,
    TimeSpan? NewEnd,
    bool Removed);

public sealed record SrtNormalizationResult(
    string Content,
    int AdjustedCueCount,
    int RemovedCueCount,
    IReadOnlyList<SrtTimelineAdjustment>? Adjustments = null);

/// <summary>
/// Parses the SRT structure needed for a read-only subtitle preview. It validates cue
/// order, time ranges and non-empty text while preserving each cue's source number.
/// </summary>
public static partial class SrtParser
{
    private static readonly TimeSpan ZeroDurationExtension = TimeSpan.FromMilliseconds(100);

    [GeneratedRegex(
        @"^\s*(?<sh>\d{1,3}):(?<sm>\d{2}):(?<ss>\d{2})[,.](?<sf>\d{3})\s*-->\s*(?<eh>\d{1,3}):(?<em>\d{2}):(?<es>\d{2})[,.](?<ef>\d{3})(?<suffix>\s.*)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex TimeCodeRegex();

    public static SubtitleDocument Parse(string content)
    {
        var parsed = ParseBlocks(content, allowZeroDuration: false);
        return new SubtitleDocument(parsed.Select(block => block.Cue).ToList());
    }

    /// <summary>
    /// Repairs generated cues whose end equals their start by extending each available
    /// side by 100 ms. A cue is dropped only when both sides are blocked by time zero
    /// or adjacent cues. Backward ranges and all other structural errors still fail.
    /// </summary>
    public static SrtNormalizationResult NormalizeZeroDurationCues(string content)
    {
        var parsed = ParseBlocks(content, allowZeroDuration: true);
        var keptBlocks = new List<string>(parsed.Count);
        var adjustments = new List<SrtTimelineAdjustment>();
        var adjustedCount = 0;
        var removedCount = 0;
        SubtitleCue? previous = null;
        for (var blockIndex = 0; blockIndex < parsed.Count; blockIndex++)
        {
            var block = parsed[blockIndex];
            var cue = block.Cue;
            if (cue.End > cue.Start)
            {
                keptBlocks.Add(block.BlockText);
                previous = cue;
                continue;
            }

            var next = blockIndex + 1 < parsed.Count ? parsed[blockIndex + 1].Cue : null;
            var newStart = cue.Start;
            var newEnd = cue.End;
            if (cue.Start >= ZeroDurationExtension &&
                (previous is null || cue.Start - ZeroDurationExtension >= previous.End))
            {
                newStart = cue.Start - ZeroDurationExtension;
            }

            if (next is null || cue.End + ZeroDurationExtension <= next.Start)
            {
                newEnd = cue.End + ZeroDurationExtension;
            }

            if (newStart == newEnd)
            {
                removedCount++;
                adjustments.Add(new SrtTimelineAdjustment(
                    cue.Index,
                    cue.Start,
                    cue.End,
                    null,
                    null,
                    Removed: true));
                continue;
            }

            adjustedCount++;
            adjustments.Add(new SrtTimelineAdjustment(
                cue.Index,
                cue.Start,
                cue.End,
                newStart,
                newEnd,
                Removed: false));
            var normalizedCue = cue with { Start = newStart, End = newEnd };
            var lines = block.BlockText.Split('\n');
            var suffix = block.Timing.Groups["suffix"].Success
                ? block.Timing.Groups["suffix"].Value
                : string.Empty;
            lines[1] = $"{FormatTime(newStart)} --> {FormatTime(newEnd)}{suffix}";
            keptBlocks.Add(string.Join("\n", lines));
            previous = normalizedCue;
        }

        if (adjustedCount == 0 && removedCount == 0)
        {
            return new SrtNormalizationResult(content, 0, 0, []);
        }

        if (keptBlocks.Count == 0)
        {
            throw new InvalidDataException("字幕文件不包含可保留的字幕块。");
        }

        return new SrtNormalizationResult(
            string.Join("\n\n", keptBlocks) + "\n",
            adjustedCount,
            removedCount,
            adjustments);
    }

    private static List<ParsedSubtitleBlock> ParseBlocks(string content, bool allowZeroDuration)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidDataException("字幕文件为空。");
        }

        var normalized = content.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var blocks = Regex.Split(normalized, @"\n[ \t]*\n+");
        var parsed = new List<ParsedSubtitleBlock>(blocks.Length);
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
            if (end < start || (end == start && !allowZeroDuration))
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块的结束时间必须晚于开始时间。");
            }

            var text = string.Join("\n", lines.Skip(2)).Trim();
            if (text.Length == 0)
            {
                throw new InvalidDataException($"第 {blockIndex + 1} 个字幕块没有文本。");
            }

            parsed.Add(new ParsedSubtitleBlock(
                new SubtitleCue(index, start, end, text),
                blocks[blockIndex],
                timing));
            previousIndex = index;
        }

        return parsed.Count == 0
            ? throw new InvalidDataException("字幕文件不包含可预览的字幕块。")
            : parsed;
    }

    public static string FormatTime(TimeSpan value) =>
        $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00},{value.Milliseconds:000}";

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

    private sealed record ParsedSubtitleBlock(SubtitleCue Cue, string BlockText, Match Timing);
}
