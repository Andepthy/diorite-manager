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

}
