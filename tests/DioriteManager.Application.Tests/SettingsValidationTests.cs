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

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
