using System.Globalization;

namespace DioriteManager.Application.Playlists;

public static class VideoChapterTextFormatter
{
    public static string Format(IReadOnlyList<PlaylistVideoChapterDto> chapters)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        return string.Join(
            Environment.NewLine,
            chapters.Select(chapter =>
                $"{FormatTimestamp(chapter.StartTime)} {NormalizeTitle(chapter.Title)}"));
    }

    private static string FormatTimestamp(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        var totalHours = (long)time.TotalHours;
        return totalHours > 0
            ? $"{totalHours.ToString(CultureInfo.InvariantCulture)}:{time.Minutes:D2}:{time.Seconds:D2}"
            : $"{time.Minutes:D2}:{time.Seconds:D2}";
    }

    private static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "未命名章节" : title.Trim();
}
