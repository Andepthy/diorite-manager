using DioriteManager.Application.Settings;
using DioriteManager.Application.TextProcessing;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Tests;

public sealed class TextFilePostProcessorTests
{
    private readonly TextFilePostProcessor _processor = new(
        new ChineseSubtitlePostProcessor(new OpenCcTraditionalToSimplifiedConverter()));

    [Fact]
    public void Process_ReplacementOnlyPreservesLineEndingsBlankLinesAndWhitespace()
    {
        var result = _processor.Process(
            "  奥利弗  \r\n\r\n他妈的\r\n",
            new TranslationPostProcessingOptions(true, false, false),
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("他妈的", string.Empty)
            ]);

        Assert.Equal("  Oliver  \r\n\r\n\r\n", result.Text);
        Assert.Equal(3, result.LineCount);
        Assert.Equal(2, result.ChangedLineCount);
    }

    [Fact]
    public void Process_SanitizeOnlyAppliesPunctuationRulesAndTrimsLines()
    {
        var result = _processor.Process(
            "你好。 世界，测试、啊... 真的…… 好  。\r\n\r\n第二行\r\n",
            new TranslationPostProcessingOptions(false, true, false));

        Assert.Equal("你好 世界 测试 啊… 真的… 好\r\n\r\n第二行\r\n", result.Text);
        Assert.Equal(3, result.LineCount);
        Assert.Equal(1, result.ChangedLineCount);
    }

    [Fact]
    public void Process_ConversionOnlyPreservesWhitespaceAndSkipsRegionalVocabulary()
    {
        var result = _processor.Process(
            "  軟體與計程車的影片，乾隆與瞭解  ",
            new TranslationPostProcessingOptions(false, false, true));

        Assert.Equal("  软体与计程车的影片，乾隆与了解  ", result.Text);
        Assert.Equal(1, result.LineCount);
        Assert.Equal(1, result.ChangedLineCount);
    }

    [Fact]
    public void Process_EachFlagRunsIndependently()
    {
        const string text = "奥利弗。\r\n";
        var rules = new[] { new TextReplacementRule("奥利弗", "Oliver") };

        var replacementOnly = _processor.Process(
            text,
            new TranslationPostProcessingOptions(true, false, false),
            rules);
        var sanitizeOnly = _processor.Process(
            text,
            new TranslationPostProcessingOptions(false, true, false),
            rules);

        Assert.Equal("Oliver。\r\n", replacementOnly.Text);
        Assert.Equal("奥利弗\r\n", sanitizeOnly.Text);
    }

    [Fact]
    public void Process_DisabledOptionsReturnOriginalTextWithoutChanges()
    {
        const string text = "  軟體，CAT。\r\n";
        var result = _processor.Process(
            text,
            TranslationPostProcessingOptions.None,
            [new TextReplacementRule("CAT", "dog")]);

        Assert.Equal(text, result.Text);
        Assert.Equal(1, result.LineCount);
        Assert.Equal(0, result.ChangedLineCount);
    }

    [Fact]
    public void Process_EmptyInputHasNoLines()
    {
        var result = _processor.Process(
            string.Empty,
            TranslationPostProcessingOptions.Default,
            [new TextReplacementRule("a", "b")]);

        Assert.Equal(string.Empty, result.Text);
        Assert.Equal(0, result.LineCount);
        Assert.Equal(0, result.ChangedLineCount);
    }

    [Fact]
    public void Process_TextWithoutTrailingNewlineCountsSingleLine()
    {
        var result = _processor.Process(
            "漢語",
            new TranslationPostProcessingOptions(false, false, true));

        Assert.Equal("汉语", result.Text);
        Assert.Equal(1, result.LineCount);
        Assert.Equal(1, result.ChangedLineCount);
    }
}
