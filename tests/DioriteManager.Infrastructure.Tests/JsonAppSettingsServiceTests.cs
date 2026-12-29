using DioriteManager.Application.Settings;
using DioriteManager.Infrastructure.Settings;

namespace DioriteManager.Infrastructure.Tests;

public sealed class JsonAppSettingsServiceTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-app-settings-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task LoadAsync_MissingFileReturnsDefaults()
    {
        var service = new JsonAppSettingsService(Path.Combine(_tempDirectory, "appsettings.json"));

        var loaded = await service.LoadAsync();

        Assert.Equal(AppSettings.Default, loaded);
        Assert.False(File.Exists(service.SettingsFilePath));
    }

    [Fact]
    public async Task SaveAsync_RoundTripsAndReplacesExistingFile()
    {
        var settingsPath = Path.Combine(_tempDirectory, "appsettings.json");
        var service = new JsonAppSettingsService(settingsPath);
        var first = new AppSettings
        {
            YtDlpPath = "C:\\Tools\\yt-dlp.exe",
            FasterWhisperPath = null,
            VideoCaptionerPath = "C:\\Tools\\VideoCaptioner.exe",
            LlmBatchSize = 30,
            LlmThreadCount = 7,
            LlmProfiles =
            [
                new LlmTranslationProfile
                {
                    Id = Guid.NewGuid(),
                    Name = "DeepSeek",
                    ApiBase = "https://api.deepseek.com/v1",
                    Model = "deepseek-chat",
                    ApiKey = "test-plain-api-key"
                }
            ],
            Theme = AppThemePreference.Dark,
            TaskCompletionNotificationEnabled = false,
            TextReplacementRules =
            [
                new TextReplacementRule("奥利弗", "Oliver"),
                new TextReplacementRule("他妈的", string.Empty)
            ]
        };

        await service.SaveAsync(first);
        var loaded = await service.LoadAsync();

        Assert.Equal(first.YtDlpPath, loaded.YtDlpPath);
        Assert.Equal(first.FasterWhisperPath, loaded.FasterWhisperPath);
        Assert.Equal(first.VideoCaptionerPath, loaded.VideoCaptionerPath);
        Assert.Equal(first.LlmBatchSize, loaded.LlmBatchSize);
        Assert.Equal(first.LlmThreadCount, loaded.LlmThreadCount);
        Assert.Equal(first.Theme, loaded.Theme);
        Assert.False(loaded.TaskCompletionNotificationEnabled);
        Assert.Equal(first.LlmProfiles, loaded.LlmProfiles);
        Assert.Equal(first.TextReplacementRules, loaded.TextReplacementRules);
        Assert.Equal("test-plain-api-key", Assert.Single(loaded.LlmProfiles).ApiKey);
        var savedJson = await File.ReadAllTextAsync(settingsPath);
        Assert.Contains("test-plain-api-key", savedJson, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.tmp"));

        var second = first with { Theme = AppThemePreference.Light, FasterWhisperPath = null };
        await service.SaveAsync(second);

        var reloaded = await service.LoadAsync();
        Assert.Equal(second.Theme, reloaded.Theme);
        Assert.Equal(second.LlmProfiles, reloaded.LlmProfiles);
        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.tmp"));
    }

    [Fact]
    public async Task LoadAsync_MissingNotificationSettingDefaultsToEnabled()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settingsPath = Path.Combine(_tempDirectory, "appsettings.json");
        await File.WriteAllTextAsync(settingsPath, """{"theme":"dark"}""");
        var service = new JsonAppSettingsService(settingsPath);

        var loaded = await service.LoadAsync();

        Assert.True(loaded.TaskCompletionNotificationEnabled);
        Assert.Equal(AppThemePreference.Dark, loaded.Theme);
        Assert.Empty(loaded.TextReplacementRules);
    }

    [Fact]
    public async Task LoadAsync_MissingMembersKeepModelDefaults()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settingsPath = Path.Combine(_tempDirectory, "appsettings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """{"theme":"dark","llmProfiles":[{"name":"DeepSeek"}]}""");
        var service = new JsonAppSettingsService(settingsPath);

        var loaded = await service.LoadAsync();

        Assert.True(loaded.TaskCompletionNotificationEnabled);
        Assert.Equal(AppThemePreference.Dark, loaded.Theme);
        Assert.Equal(LlmTranslationSettingsValidation.DefaultBatchSize, loaded.LlmBatchSize);
        Assert.Equal(LlmTranslationSettingsValidation.DefaultThreadCount, loaded.LlmThreadCount);
        Assert.Empty(loaded.TextReplacementRules);
        var profile = Assert.Single(loaded.LlmProfiles);
        Assert.Equal("DeepSeek", profile.Name);
        Assert.Equal(string.Empty, profile.ApiBase);
        Assert.Equal(string.Empty, profile.Model);
        Assert.Equal(string.Empty, profile.ApiKey);

        await service.SaveAsync(loaded);
        var savedJson = await File.ReadAllTextAsync(settingsPath);
        Assert.Contains("\"Theme\": \"dark\"", savedJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_InvalidJsonThrowsInvalidDataExceptionWithPath()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settingsPath = Path.Combine(_tempDirectory, "appsettings.json");
        await File.WriteAllTextAsync(settingsPath, "{ not valid json");
        var service = new JsonAppSettingsService(settingsPath);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadAsync());

        Assert.Contains(settingsPath, exception.Message);
        Assert.IsType<System.Text.Json.JsonException>(exception.InnerException);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
