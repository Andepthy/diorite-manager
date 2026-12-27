using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Tests;

public sealed class LlmProfileValidationTests
{
    private static LlmTranslationProfile ValidProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Default",
        ApiBase = "https://api.openai.com/v1",
        Model = "gpt-4o-mini"
    };

    [Fact]
    public void Normalize_TrimsTextAndKeepsApiKey()
    {
        var normalized = LlmProfileValidation.Normalize(ValidProfile() with
        {
            Name = "  翻译  ",
            ApiBase = "  https://example.test/v1  ",
            Model = "  model-name  ",
            ApiKey = "  test-plain-key  "
        });

        Assert.Equal("翻译", normalized.Name);
        Assert.Equal("https://example.test/v1", normalized.ApiBase);
        Assert.Equal("model-name", normalized.Model);
        Assert.Equal("test-plain-key", normalized.ApiKey);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(10, 25)]
    [InlineData(50, 50)]
    public void GlobalTranslationSettings_AcceptBatchAndThreadBoundaries(int batchSize, int threadCount)
    {
        Assert.Null(LlmTranslationSettingsValidation.ValidateBatchSize(batchSize));
        Assert.Null(LlmTranslationSettingsValidation.ValidateThreadCount(threadCount));
    }

    [Theory]
    [InlineData(4, 1, "LlmBatchSize")]
    [InlineData(51, 1, "LlmBatchSize")]
    [InlineData(5, 0, "LlmThreadCount")]
    [InlineData(5, 51, "LlmThreadCount")]
    public void SettingsValidation_RejectsOutOfRangeGlobalTranslationSettings(
        int batchSize,
        int threadCount,
        string field)
    {
        var errors = SettingsValidation.Validate(new AppSettings
        {
            LlmBatchSize = batchSize,
            LlmThreadCount = threadCount
        });

        Assert.Contains(field, errors.Keys);
    }

    [Theory]
    [InlineData("ftp://example.test/v1")]
    [InlineData("relative/path")]
    [InlineData("https://user:password@example.test/v1")]
    [InlineData("https://example.test/v1?api_key=secret")]
    [InlineData("https://example.test/v1#fragment")]
    [InlineData("")]
    public void Validate_RejectsUnsafeOrMissingApiBase(string apiBase)
    {
        var errors = LlmProfileValidation.Validate(ValidProfile() with { ApiBase = apiBase });

        Assert.Contains(LlmProfileValidation.ApiBaseField, errors.Keys);
    }

    [Fact]
    public void Validate_RequiresNameAndModelAndCapsApiKeyLength()
    {
        var errors = LlmProfileValidation.Validate(ValidProfile() with
        {
            Name = " ",
            Model = " "
        });

        Assert.Contains(LlmProfileValidation.NameField, errors.Keys);
        Assert.Contains(LlmProfileValidation.ModelField, errors.Keys);
        Assert.NotNull(LlmProfileValidation.ValidateApiKey(
            new string('x', LlmProfileValidation.MaxApiKeyLength + 1),
            required: true));
        Assert.Null(LlmProfileValidation.ValidateApiKey("", required: false));
    }
}
