using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Tests;

public sealed class SettingsValidationTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-settings-tests-{Guid.NewGuid():N}");

    [Fact]
    public void Normalize_TrimsAndConvertsBlankPathsToNull()
    {
        var settings = SettingsValidation.Normalize(new AppSettings
        {
            YtDlpPath = "  C:\\Tools\\yt-dlp.exe  ",
            FasterWhisperPath = "   ",
            Theme = AppThemePreference.Dark
        });

        Assert.Equal("C:\\Tools\\yt-dlp.exe", settings.YtDlpPath);
        Assert.Null(settings.FasterWhisperPath);
        Assert.Equal(AppThemePreference.Dark, settings.Theme);
    }

    [Fact]
    public void Validate_RejectsRelativeAndMissingPaths()
    {
        var settings = new AppSettings
        {
            YtDlpPath = "yt-dlp.exe",
            FasterWhisperPath = Path.Combine(_tempDirectory, "missing.exe")
        };

        var errors = SettingsValidation.Validate(settings);

        Assert.Contains("绝对路径", errors[SettingsValidation.YtDlpPathField]);
        Assert.Contains("找不到", errors[SettingsValidation.FasterWhisperPathField]);
    }

    [Fact]
    public void Validate_AcceptsExistingAbsolutePathAndEmptyOptionalPaths()
    {
        Directory.CreateDirectory(_tempDirectory);
        var executablePath = Path.Combine(_tempDirectory, "tool.exe");
        File.WriteAllText(executablePath, string.Empty);

        var errors = SettingsValidation.Validate(new AppSettings
        {
            YtDlpPath = executablePath,
            FasterWhisperPath = " ",
            Theme = AppThemePreference.System
        });

        Assert.Empty(errors);
    }

    [Fact]
    public void Normalize_TrimsTextReplacementRulesAndReplacesNullWithEmpty()
    {
        var normalized = SettingsValidation.Normalize(new AppSettings
        {
            TextReplacementRules =
            [
                new TextReplacementRule("  奥利弗  ", "  Oliver  "),
                new TextReplacementRule("  删除  ", "   ")
            ]
        });

        Assert.Equal(
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("删除", string.Empty)
            ],
            normalized.TextReplacementRules);
        Assert.Empty(SettingsValidation.Normalize(new AppSettings { TextReplacementRules = null! }).TextReplacementRules);
    }

    [Fact]
    public void Validate_RejectsInvalidDuplicateAndTooManyTextReplacementRules()
    {
        var emptySource = SettingsValidation.Validate(new AppSettings
        {
            TextReplacementRules = [new TextReplacementRule("   ", "x")]
        });
        Assert.Contains("原文", emptySource[SettingsValidation.TextReplacementRulesField]);

        var duplicate = SettingsValidation.Validate(new AppSettings
        {
            TextReplacementRules =
            [
                new TextReplacementRule("foo", "bar"),
                new TextReplacementRule("foo", "baz")
            ]
        });
        Assert.Contains("重复", duplicate[SettingsValidation.TextReplacementRulesField]);

        var tooLong = SettingsValidation.Validate(new AppSettings
        {
            TextReplacementRules =
            [
                new TextReplacementRule(new string('a', TextReplacementRuleValidation.MaxSourceLength + 1), "x")
            ]
        });
        Assert.Contains("超过", tooLong[SettingsValidation.TextReplacementRulesField]);

        var tooMany = SettingsValidation.Validate(new AppSettings
        {
            TextReplacementRules = Enumerable.Range(0, TextReplacementRuleValidation.MaxRuleCount + 1)
                .Select(index => new TextReplacementRule($"来源{index}", "x"))
                .ToArray()
        });
        Assert.Contains("不能超过", tooMany[SettingsValidation.TextReplacementRulesField]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
