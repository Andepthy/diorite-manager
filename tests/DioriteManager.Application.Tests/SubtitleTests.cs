using DioriteManager.Application.Subtitles;

namespace DioriteManager.Application.Tests;

public sealed class SubtitleTests
{
    [Fact]
    public void SrtParser_ParsesBomCrLfMultilineAndBothFractionSeparators()
    {
        const string text = "\uFEFF1\r\n00:00:00,500 --> 00:00:02,250\r\nHello\r\nworld\r\n\r\n" +
                            "2\r\n00:01:02.000 --> 00:01:04.125\r\nSecond cue\r\n";

        var document = SrtParser.Parse(text);

        Assert.Equal(2, document.Cues.Count);
        Assert.Equal(1, document.Cues[0].Index);
        Assert.Equal(TimeSpan.FromMilliseconds(500), document.Cues[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(2250), document.Cues[0].End);
        Assert.Equal("Hello\nworld", document.Cues[0].Text);
        Assert.Equal(2, document.Cues[1].Index);
        Assert.Equal(TimeSpan.FromSeconds(62), document.Cues[1].Start);
        Assert.Equal("Second cue", document.Cues[1].Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a subtitle")]
    [InlineData("1\n00:00:05,000 --> 00:00:01,000\nBackwards\n")]
    [InlineData("1\n00:00:00,000 --> 00:00:01,000\nHello\n\n2\n00:00:01,000 --> bad\nSecond\n")]
    [InlineData("1\n00:00:00,000 --> 00:00:01,000\n\n")]
    [InlineData("02\n00:00:00,000 --> 00:00:01,000\nThen\n\n01\n00:00:02,000 --> 00:00:03,000\nOut of order\n")]
    public void SrtParser_RejectsInvalidStructureAndTimeRanges(string text)
    {
        Assert.Throws<InvalidDataException>(() => SrtParser.Parse(text));
    }

    [Fact]
    public void NormalizeZeroDurationCues_ExtendsBothAvailableSidesBy100Milliseconds()
    {
        const string text =
            "1\n00:00:00,000 --> 00:00:01,000\nOne\n\n" +
            "2\n00:00:02,000 --> 00:00:02,000\nZero\n\n" +
            "3\n00:00:03,000 --> 00:00:04,000\nThree\n";

        var result = SrtParser.NormalizeZeroDurationCues(text);

        Assert.Equal(1, result.AdjustedCueCount);
        Assert.Equal(0, result.RemovedCueCount);
        var zero = SrtParser.Parse(result.Content).Cues[1];
        Assert.Equal(2, zero.Index);
        Assert.Equal(TimeSpan.FromMilliseconds(1900), zero.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(2100), zero.End);
        Assert.Equal("Zero", zero.Text);
        Assert.Contains("2\n00:00:01,900 --> 00:00:02,100\nZero", result.Content);
    }

    [Fact]
    public void NormalizeZeroDurationCues_ExtendsAfterOnlyAtTimeZero()
    {
        const string text = "1\n00:00:00,000 --> 00:00:00,000\nStart\n";

        var result = SrtParser.NormalizeZeroDurationCues(text);

        Assert.Equal(1, result.AdjustedCueCount);
        Assert.Equal(0, result.RemovedCueCount);
        var cue = Assert.Single(SrtParser.Parse(result.Content).Cues);
        Assert.Equal(TimeSpan.Zero, cue.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(100), cue.End);
    }

    [Fact]
    public void NormalizeZeroDurationCues_ExtendsBeforeOnlyWhenNextCueBlocksTheEnd()
    {
        const string text =
            "1\n00:00:00,000 --> 00:00:00,500\nOne\n\n" +
            "2\n00:00:01,000 --> 00:00:01,000\nZero\n\n" +
            "3\n00:00:01,000 --> 00:00:02,000\nThree\n";

        var result = SrtParser.NormalizeZeroDurationCues(text);

        Assert.Equal(1, result.AdjustedCueCount);
        Assert.Equal(0, result.RemovedCueCount);
        var zero = SrtParser.Parse(result.Content).Cues[1];
        Assert.Equal(TimeSpan.FromMilliseconds(900), zero.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), zero.End);
    }

    [Fact]
    public void NormalizeZeroDurationCues_DropsCueOnlyWhenBothSidesAreBlocked()
    {
        const string text =
            "1\n00:00:00,000 --> 00:00:01,000\nOne\n\n" +
            "2\n00:00:01,000 --> 00:00:01,000\nDropped\n\n" +
            "3\n00:00:01,000 --> 00:00:02,000\nThree\n";

        var result = SrtParser.NormalizeZeroDurationCues(text);

        Assert.Equal(0, result.AdjustedCueCount);
        Assert.Equal(1, result.RemovedCueCount);
        var document = SrtParser.Parse(result.Content);
        Assert.Equal([1, 3], document.Cues.Select(cue => cue.Index));
        Assert.DoesNotContain("Dropped", result.Content);
    }

    [Fact]
    public void NormalizeZeroDurationCues_LeavesValidSubtitleTextUnchanged()
    {
        const string text = "1\r\n00:00:00,000 --> 00:00:01,000\r\nHello\r\n";

        var result = SrtParser.NormalizeZeroDurationCues(text);

        Assert.Equal(0, result.AdjustedCueCount);
        Assert.Equal(0, result.RemovedCueCount);
        Assert.Equal(text, result.Content);
    }

}
