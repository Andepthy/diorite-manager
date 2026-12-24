using DioriteManager.Core.Jobs;

namespace DioriteManager.Core.Tests;

public sealed class TranscriptionJobValidationTests
{
    [Fact]
    public void DefaultsAndSupportedModels_IncludeFullWhisperFamilyAndVerifiedDefault()
    {
        var options = TranscriptionJobOptions.Default;

        Assert.Equal("large-v3-turbo", options.Model);
        Assert.Equal("en", options.Language);
        Assert.Contains("large-v3", TranscriptionJobOptions.SupportedModels);
        Assert.Contains("large-v2", TranscriptionJobOptions.SupportedModels);
        Assert.Contains("medium", TranscriptionJobOptions.SupportedModels);
        Assert.Contains("small.en", TranscriptionJobOptions.SupportedModels);
        Assert.Contains("tiny", TranscriptionJobOptions.SupportedModels);
        Assert.Contains("distil-large-v3", TranscriptionJobOptions.SupportedModels);
        Assert.Null(TranscriptionJobValidation.Validate(options));
    }

    [Fact]
    public void Validation_AllowsFreeLanguageTextAndAutoDetectButRejectsUnknownModels()
    {
        Assert.Null(TranscriptionJobValidation.Validate(
            TranscriptionJobOptions.Default with { Model = "small.en", Language = "Chinese" }));
        Assert.Null(TranscriptionJobValidation.Validate(
            TranscriptionJobOptions.Default with { Language = "  " }));
        Assert.Equal(16, TranscriptionJobOptions.SupportedModels.Count);

        Assert.Contains("模型", TranscriptionJobValidation.Validate(
            TranscriptionJobOptions.Default with { Model = "unknown-model" }));
        Assert.Contains("语言无效", TranscriptionJobValidation.Validate(
            TranscriptionJobOptions.Default with { Language = new string('x', 65) }));
        Assert.Contains("语言无效", TranscriptionJobValidation.Validate(
            TranscriptionJobOptions.Default with { Language = "en\n--model" }));
    }
}
