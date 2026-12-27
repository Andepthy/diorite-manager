using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Tests;

public sealed class LlmProfileValidationTests
{
    private static LlmTranslationProfile ValidProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Default",
        ApiBase = "https://api.openai.com/v1",
        Model = "gpt-4o-mini",
        BatchSize = 20,
        ThreadCount = 4
    };

    [Fact]
    public void Normalize_TrimsTextAndKeepsNumericSettings()
    {
        var normalized = LlmProfileValidation.Normalize(ValidProfile() with
        {
            Name = "  翻译  ",
            ApiBase = "  https://example.test/v1  ",
            Model = "  model-name  ",
            ApiKey = "  test-plain-key  ",
            BatchSize = 5,
            ThreadCount = 50
        });

        Assert.Equal("翻译", normalized.Name);
        Assert.Equal("https://example.test/v1", normalized.ApiBase);
        Assert.Equal("model-name", normalized.Model);
        Assert.Equal("test-plain-key", normalized.ApiKey);
        Assert.Equal(5, normalized.BatchSize);
        Assert.Equal(50, normalized.ThreadCount);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(10, 25)]
    [InlineData(50, 50)]
    public void Validate_AcceptsBatchAndThreadBoundaries(int batchSize, int threadCount)
    {
        var errors = LlmProfileValidation.Validate(ValidProfile() with
        {
            BatchSize = batchSize,
            ThreadCount = threadCount
        });

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(4, 1, "BatchSize")]
    [InlineData(51, 1, "BatchSize")]
    [InlineData(5, 0, "ThreadCount")]
    [InlineData(5, 51, "ThreadCount")]
    public void Validate_RejectsOutOfRangeBatchOrThreadSettings(
        int batchSize,
        int threadCount,
        string field)
    {
        var errors = LlmProfileValidation.Validate(ValidProfile() with
        {
            BatchSize = batchSize,
            ThreadCount = threadCount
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
