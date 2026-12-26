using System.Globalization;

namespace DioriteManager.Application.Downloads;

/// <summary>
/// Builds the human-readable labels shown in the quality dropdowns. Format ids stay
/// internal (used only for yt-dlp argument selection); the UI shows resolution /
/// bitrate and an approximate or exact download size instead of file extensions.
/// </summary>
public static class DownloadFormatFormatter
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string FormatVideoQuality(YtDlpVideoFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var parts = new List<string>();
        if (format.Height is > 0)
        {
            var resolution = $"{format.Height.Value.ToString(CultureInfo.InvariantCulture)}p";
            if (format.Fps is > 0)
            {
                resolution += Math.Round(format.Fps.Value).ToString(CultureInfo.InvariantCulture);
            }

            parts.Add(resolution);
        }
        else
        {
            parts.Add("未知分辨率");
        }

        if (format.BitrateKbps is > 0)
        {
            parts.Add($"{format.BitrateKbps.Value.ToString("0", CultureInfo.InvariantCulture)} kbps");
        }

        parts.Add(FormatSize(format.FileSizeBytes, format.IsFileSizeApproximate));
        return string.Join(" · ", parts);
    }

    public static string FormatAudioQuality(YtDlpAudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var parts = new List<string>();
        parts.Add(format.BitrateKbps is > 0
            ? $"{format.BitrateKbps.Value.ToString("0", CultureInfo.InvariantCulture)} kbps"
            : "未知码率");
        parts.Add(FormatSize(format.FileSizeBytes, format.IsFileSizeApproximate));
        return string.Join(" · ", parts);
    }

    public static string FormatSize(long? bytes, bool isApproximate)
    {
        if (bytes is not > 0)
        {
            return "大小未知";
        }

        var value = (double)bytes.Value;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < SizeUnits.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        var text = unitIndex == 0
            ? $"{bytes.Value.ToString(CultureInfo.InvariantCulture)} {SizeUnits[unitIndex]}"
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {SizeUnits[unitIndex]}";
        return isApproximate ? $"约 {text}" : text;
    }
}
