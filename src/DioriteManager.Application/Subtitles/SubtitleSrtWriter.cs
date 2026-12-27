using System.Text;

namespace DioriteManager.Application.Subtitles;

public static class SubtitleSrtWriter
{
    public static string Write(IReadOnlyList<SubtitleCue> cues)
    {
        ArgumentNullException.ThrowIfNull(cues);
        if (cues.Count == 0)
        {
            throw new InvalidDataException("字幕文件不包含可写入的字幕块。");
        }

        var builder = new StringBuilder();
        for (var index = 0; index < cues.Count; index++)
        {
            var cue = cues[index];
            if (cue.End <= cue.Start)
            {
                throw new InvalidDataException($"第 {cue.Index} 条字幕的结束时间必须晚于开始时间。");
            }

            var text = cue.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (text.Length == 0)
            {
                throw new InvalidDataException($"第 {cue.Index} 条字幕没有文本。");
            }

            if (index > 0)
            {
                builder.Append('\n');
            }

            builder.Append(cue.Index).Append('\n');
            builder.Append(FormatTime(cue.Start))
                .Append(" --> ")
                .Append(FormatTime(cue.End))
                .Append('\n');
            builder.Append(text).Append('\n');
        }

        return builder.ToString();
    }

    public static string FormatTime(TimeSpan value) =>
        $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00},{value.Milliseconds:000}";
}
