using DioriteManager.Application.Downloads;

namespace DioriteManager.Application.Tests;

public sealed class DownloadFormatFormatterTests
{
    [Fact]
    public void FormatVideoQuality_ShowsResolutionBitrateAndSizeWithoutExtensionOrFormatId()
    {
        var format = new YtDlpVideoFormat(
            "313",
            "vp9",
            2160,
            60,
            "webm",
            18551,
            1610612736,
            IsFileSizeApproximate: false);

        var text = DownloadFormatFormatter.FormatVideoQuality(format);

        Assert.Equal("2160p60 · 18551 kbps · 1.5 GB", text);
        Assert.DoesNotContain("webm", text);
        Assert.DoesNotContain("313", text);
        Assert.DoesNotContain("[", text);
    }

    [Fact]
    public void FormatVideoQuality_MarksApproximateAndMissingSizes()
    {
        var approximate = new YtDlpVideoFormat("137", "avc1", 1080, 30, "mp4", 3038, 132120576, IsFileSizeApproximate: true);
        var unknown = new YtDlpVideoFormat("248", "vp9", 1080, 30, "webm", 1158);

        Assert.Equal("1080p30 · 3038 kbps · 约 126 MB", DownloadFormatFormatter.FormatVideoQuality(approximate));
        Assert.Equal("1080p30 · 1158 kbps · 大小未知", DownloadFormatFormatter.FormatVideoQuality(unknown));
    }

    [Fact]
    public void FormatAudioQuality_ShowsBitrateAndSizeWithoutExtensionOrFormatId()
    {
        var format = new YtDlpAudioFormat("140", "mp4a", 129.5, "m4a", 44100, 132120576);

        var text = DownloadFormatFormatter.FormatAudioQuality(format);

        Assert.Equal("130 kbps · 126 MB", text);
        Assert.DoesNotContain("m4a", text);
        Assert.DoesNotContain("140", text);
        Assert.DoesNotContain("[", text);
    }

    [Fact]
    public void FormatSize_UsesBinaryUnitsAndHandlesSmallOrUnknownValues()
    {
        Assert.Equal("大小未知", DownloadFormatFormatter.FormatSize(null, false));
        Assert.Equal("大小未知", DownloadFormatFormatter.FormatSize(0, false));
        Assert.Equal("512 B", DownloadFormatFormatter.FormatSize(512, false));
        Assert.Equal("2 KB", DownloadFormatFormatter.FormatSize(2048, false));
        Assert.Equal("约 2 KB", DownloadFormatFormatter.FormatSize(2048, true));
        Assert.Equal("1 GB", DownloadFormatFormatter.FormatSize(1073741824, false));
    }
}
