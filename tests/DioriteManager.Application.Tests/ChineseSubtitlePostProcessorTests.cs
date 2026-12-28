using DioriteManager.Application.Settings;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Tests;

public sealed class ChineseSubtitlePostProcessorTests
{
    private readonly ChineseSubtitlePostProcessor _processor =
        new(new OpenCcTraditionalToSimplifiedConverter());

    [Fact]
    public void Process_AppliesCustomRulesInOrderAndRemovesEmptiedLines()
    {
        var rules = new[]
        {
            new TextReplacementRule("奥利弗", "Oliver"),
            new TextReplacementRule("他妈的", string.Empty),
            new TextReplacementRule("他妈", "靠")
        };

        var result = _processor.Process(
            "奥利弗说他妈的\n他妈的\n他妈",
            new TranslationPostProcessingOptions(
                ApplyCustomReplacements: true,
                ApplySanitize: false,
                ConvertTraditionalToSimplified: false),
            rules);

        Assert.Equal("Oliver说\n靠", result);
    }

    [Fact]
    public void Process_KeepsOriginalTranslationWhenEveryLineBecomesEmpty()
    {
        var result = _processor.Process(
            "他妈的",
            new TranslationPostProcessingOptions(true, false, false),
            [new TextReplacementRule("他妈的", string.Empty)]);

        Assert.Equal("他妈的", result);
    }

    [Fact]
    public void Process_AppliesBuiltInSanitizeRulesAndCollapsesSpaces()
    {
        var result = _processor.Process(
            "你好。 世界，测试、啊... 真的…… 好  。",
            new TranslationPostProcessingOptions(
                ApplyCustomReplacements: false,
                ApplySanitize: true,
                ConvertTraditionalToSimplified: false));

        Assert.Equal("你好 世界 测试 啊… 真的… 好", result);
    }

    [Fact]
    public void Process_RunsCustomThenSanitizeThenTraditionalConversion()
    {
        var result = _processor.Process(
            "CAT，漢語",
            TranslationPostProcessingOptions.Default,
            [new TextReplacementRule("CAT", "狗，")]);

        Assert.Equal("狗 汉语", result);
    }

    [Fact]
    public void Process_ConvertsTraditionalCharactersWithoutRegionalVocabulary()
    {
        var result = _processor.Process(
            "軟體與計程車的影片，乾隆與瞭解",
            new TranslationPostProcessingOptions(
                ApplyCustomReplacements: false,
                ApplySanitize: false,
                ConvertTraditionalToSimplified: true));

        Assert.Equal("软体与计程车的影片，乾隆与了解", result);
    }

    [Fact]
    public void Process_DisabledOptionsLeaveTextUntouched()
    {
        const string text = "軟體，CAT。";
        var result = _processor.Process(
            text,
            TranslationPostProcessingOptions.None,
            [new TextReplacementRule("CAT", "dog")]);

        Assert.Equal(text, result);
    }

    [Fact]
    public void Process_PreservesLineBreaksAndTrimsEdgeWhitespace()
    {
        var result = _processor.Process(
            "  第一行  \r\n\r\n 第二行  ",
            new TranslationPostProcessingOptions(false, true, false));

        Assert.Equal("第一行\n第二行", result);
    }
}
