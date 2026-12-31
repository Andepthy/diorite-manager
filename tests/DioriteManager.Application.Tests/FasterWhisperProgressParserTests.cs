using DioriteManager.Application.Transcription;

namespace DioriteManager.Application.Tests;

public sealed class FasterWhisperProgressParserTests
{
    [Theory]
    [InlineData(" 45% | 2046/4564 | 01:52<<02:18 | 18.13 audio seconds/s", 45, "02:18")]
    [InlineData("  5% |  210/4564 | 00:05<<01:57 | 37.12 audio seconds/s", 5, "01:57")]
    [InlineData("100% | 4564/4564 | 02:18<<00:00 | 42.00 audio seconds/s", 100, "00:00")]
    [InlineData(" 12% | 527/4564 | 00:29<<1:02:47 | 17.76 audio seconds/s", 12, "1:02:47")]
    public void TryParse_ExtractsPercentAndRemainingTime(string line, double expectedPercent, string expectedEta)
    {
        var parsed = FasterWhisperProgressParser.TryParse(line, out var progress);

        Assert.True(parsed);
        Assert.Equal(expectedPercent, progress.Percent);
        Assert.Equal(expectedEta, progress.EtaText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Starting batched faster-whisper inference.")]
    [InlineData("[stdout] Operation finished in:  0:02:18.044")]
    [InlineData("101% | 1/1 | 00:00<<00:00 | 1 audio seconds/s")]
    [InlineData("45% | 2046/4564 | 01:52 | 18.13 audio seconds/s")]
    public void TryParse_IgnoresNonProgressOrOutOfRangeLines(string line)
    {
        Assert.False(FasterWhisperProgressParser.TryParse(line, out _));
    }
}
