using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed record ThemeOption(AppThemePreference Value, string Label);

/// <summary>
/// ViewModel for local-only, non-secret application preferences. Changes are validated
/// and persisted automatically after a short debounce; there is no separate save step.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly TimeSpan AutoSaveDelay = TimeSpan.FromMilliseconds(450);

    private readonly IAppSettingsService _settingsService;
    private readonly IFilePickerService _filePickerService;
    private readonly IThemeApplier _themeApplier;
    private readonly IExternalUriLauncher _externalUriLauncher;
    private readonly ILlmCredentialStore _llmCredentialStore;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _autoSaveCancellation;
    private AppSettings _settings = AppSettings.Default;
    private bool _isLoaded;

    public IReadOnlyList<ThemeOption> ThemeOptions { get; } =
    [
        new(AppThemePreference.System, "系统默认"),
        new(AppThemePreference.Light, "浅色"),
        new(AppThemePreference.Dark, "深色")
    ];

    [ObservableProperty]
    public partial string YtDlpPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FasterWhisperPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VideoCaptionerPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial AppThemePreference SelectedTheme { get; set; } = AppThemePreference.System;

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    [ObservableProperty]
    public partial string YtDlpPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FasterWhisperPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VideoCaptionerPathError { get; set; } = string.Empty;

    public ObservableCollection<LlmProfileListItemViewModel> LlmProfiles { get; } = [];

    public bool HasYtDlpPathError => !string.IsNullOrEmpty(YtDlpPathError);
    public bool HasFasterWhisperPathError => !string.IsNullOrEmpty(FasterWhisperPathError);
    public bool HasVideoCaptionerPathError => !string.IsNullOrEmpty(VideoCaptionerPathError);
    public bool HasLlmProfiles => LlmProfiles.Count > 0;
    public bool HasNoLlmProfiles => LlmProfiles.Count == 0;
    public string AboutVersionText => "Diorite Manager 1.0.9";
    public string AboutCopyrightText => "© 2026 Andepthy. 保留所有权利。";

    /// <summary>Requests the window's error notification. Routine saves stay silent.</summary>
    public event Action<string>? ErrorNotificationRequested;

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFilePickerService filePickerService,
        IThemeApplier themeApplier,
        IExternalUriLauncher externalUriLauncher,
        ILlmCredentialStore llmCredentialStore)
    {
        _settingsService = settingsService;
        _filePickerService = filePickerService;
        _themeApplier = themeApplier;
        _externalUriLauncher = externalUriLauncher;
        _llmCredentialStore = llmCredentialStore;
    }

    partial void OnYtDlpPathChanged(string value)
    {
        YtDlpPathError = string.Empty;
        ScheduleAutoSave();
    }

    partial void OnFasterWhisperPathChanged(string value)
    {
        FasterWhisperPathError = string.Empty;
        ScheduleAutoSave();
    }

    partial void OnVideoCaptionerPathChanged(string value)
    {
        VideoCaptionerPathError = string.Empty;
        ScheduleAutoSave();
    }

    partial void OnYtDlpPathErrorChanged(string value) => OnPropertyChanged(nameof(HasYtDlpPathError));
    partial void OnFasterWhisperPathErrorChanged(string value) => OnPropertyChanged(nameof(HasFasterWhisperPathError));
    partial void OnVideoCaptionerPathErrorChanged(string value) => OnPropertyChanged(nameof(HasVideoCaptionerPathError));

    partial void OnSelectedThemeIndexChanged(int value)
    {
        SelectedTheme = value switch
        {
            1 => AppThemePreference.Light,
            2 => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };

        if (_isLoaded)
        {
            _themeApplier.Apply(SelectedTheme);
            ScheduleAutoSave();
        }
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        _isLoaded = false;
        CancelPendingAutoSave();
        try
        {
            var settings = await _settingsService.LoadAsync(cancellationToken);
            Apply(settings);
            await RefreshLlmProfilesAsync(cancellationToken);
            _themeApplier.Apply(settings.Theme);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Apply(AppSettings.Default);
            await RefreshLlmProfilesAsync(CancellationToken.None);
            _themeApplier.Apply(AppSettings.Default.Theme);
            NotifyError($"读取设置失败：{exception.Message}");
        }
        finally
        {
            _isLoaded = true;
        }
    }

    [RelayCommand]
    private async Task BrowseYtDlpAsync()
    {
        try
        {
            var path = await _filePickerService.PickExecutableAsync();
            if (!string.IsNullOrWhiteSpace(path))
            {
                YtDlpPath = path;
            }
        }
        catch (Exception exception)
        {
            NotifyError($"无法选择 yt-dlp 文件：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task BrowseFasterWhisperAsync()
    {
        try
        {
            var path = await _filePickerService.PickExecutableAsync();
            if (!string.IsNullOrWhiteSpace(path))
            {
                FasterWhisperPath = path;
            }
        }
        catch (Exception exception)
        {
            NotifyError($"无法选择 faster-whisper-xxl 文件：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task BrowseVideoCaptionerAsync()
    {
        try
        {
            var path = await _filePickerService.PickExecutableAsync();
            if (!string.IsNullOrWhiteSpace(path))
            {
                VideoCaptionerPath = path;
            }
        }
        catch (Exception exception)
        {
            NotifyError($"无法选择 VideoCaptioner 文件：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task OpenGitHubAsync()
    {
        var (success, error) = await _externalUriLauncher.OpenAsync(
            "https://github.com/Andepthy/diorite-manager");
        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            NotifyError(error);
        }
    }

    private void ScheduleAutoSave()
    {
        if (!_isLoaded)
        {
            return;
        }

        _autoSaveCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _autoSaveCancellation = cancellation;
        _ = AutoSaveAfterDelayAsync(cancellation);
    }

    private async Task AutoSaveAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(AutoSaveDelay, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            await SaveCurrentSettingsAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A newer edit superseded this debounce window.
        }
        finally
        {
            if (ReferenceEquals(_autoSaveCancellation, cancellation))
            {
                _autoSaveCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private async Task SaveCurrentSettingsAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            var settings = SettingsValidation.Normalize(new AppSettings
            {
                YtDlpPath = YtDlpPath,
                FasterWhisperPath = FasterWhisperPath,
                VideoCaptionerPath = VideoCaptionerPath,
                LlmProfiles = _settings.LlmProfiles,
                Theme = SelectedTheme
            });
            var errors = SettingsValidation.Validate(settings);
            YtDlpPathError = errors.GetValueOrDefault(SettingsValidation.YtDlpPathField, string.Empty);
            FasterWhisperPathError = errors.GetValueOrDefault(SettingsValidation.FasterWhisperPathField, string.Empty);
            VideoCaptionerPathError = errors.GetValueOrDefault(SettingsValidation.VideoCaptionerPathField, string.Empty);
            if (errors.Count > 0)
            {
                return;
            }

            await _settingsService.SaveAsync(settings);
            _settings = settings;
        }
        catch (Exception exception)
        {
            NotifyError($"保存设置失败：{exception.Message}");
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void CancelPendingAutoSave()
    {
        _autoSaveCancellation?.Cancel();
        _autoSaveCancellation = null;
    }

    private void Apply(AppSettings settings)
    {
        _settings = settings;
        YtDlpPath = settings.YtDlpPath ?? string.Empty;
        FasterWhisperPath = settings.FasterWhisperPath ?? string.Empty;
        VideoCaptionerPath = settings.VideoCaptionerPath ?? string.Empty;
        SetThemeSelection(settings.Theme);
    }

    public IReadOnlyList<LlmTranslationProfileOption> GetTranslationProfileOptions() =>
        LlmProfiles
            .Where(profile => profile.HasApiKey)
            .Select(profile => new LlmTranslationProfileOption(
                profile.Id,
                profile.Name,
                profile.Model,
                profile.BatchSize,
                profile.ThreadCount))
            .ToList();

    public LlmProfileEditorViewModel CreateLlmProfileEditor(Guid? profileId = null)
    {
        var existing = profileId is { } id
            ? _settings.LlmProfiles.FirstOrDefault(profile => profile.Id == id)
            : null;
        var hasApiKey = existing is not null &&
                        LlmProfiles.Any(profile => profile.Id == existing.Id && profile.HasApiKey);
        return new LlmProfileEditorViewModel(this, existing, hasApiKey);
    }

    public async Task<LlmProfileSaveResult> SaveLlmProfileAsync(
        LlmProfileEditRequest request,
        CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            var existing = request.Id is { } id
                ? _settings.LlmProfiles.FirstOrDefault(profile => profile.Id == id)
                : null;
            if (request.Id.HasValue && existing is null)
            {
                return LlmProfileSaveResult.Failure(generalError: "要编辑的 LLM 配置已不存在，请刷新后重试。");
            }

            var profile = LlmProfileValidation.Normalize(new LlmTranslationProfile
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                Name = request.Name,
                ApiBase = request.ApiBase,
                Model = request.Model,
                BatchSize = request.BatchSize,
                ThreadCount = request.ThreadCount
            });
            var errors = LlmProfileValidation.Validate(profile).ToDictionary();
            var apiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? null : request.ApiKey.Trim();
            if (existing is null && apiKey is null)
            {
                errors[LlmProfileValidation.ApiKeyField] = "请填写 API Key。";
            }
            else if (apiKey is not null &&
                     LlmProfileValidation.ValidateApiKey(apiKey, required: true) is { } apiKeyError)
            {
                errors[LlmProfileValidation.ApiKeyField] = apiKeyError;
            }

            if (_settings.LlmProfiles.Any(candidate =>
                    candidate.Id != profile.Id &&
                    string.Equals(candidate.Name.Trim(), profile.Name, StringComparison.OrdinalIgnoreCase)))
            {
                errors[LlmProfileValidation.NameField] = "已存在同名的 LLM 配置。";
            }

            if (errors.Count > 0)
            {
                return LlmProfileSaveResult.Failure(errors);
            }

            string? previousApiKey = null;
            var apiKeyChanged = apiKey is not null;
            if (apiKeyChanged)
            {
                try
                {
                    previousApiKey = await _llmCredentialStore.GetApiKeyAsync(profile.Id, cancellationToken)
                        ;
                    await _llmCredentialStore.SaveApiKeyAsync(profile.Id, apiKey!, cancellationToken)
                        ;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    return LlmProfileSaveResult.Failure(
                        generalError: $"保存 API Key 失败：{exception.Message}");
                }
            }

            var profiles = _settings.LlmProfiles.ToList();
            var existingIndex = profiles.FindIndex(candidate => candidate.Id == profile.Id);
            if (existingIndex >= 0)
            {
                profiles[existingIndex] = profile;
            }
            else
            {
                profiles.Add(profile);
            }

            var updated = _settings with { LlmProfiles = profiles.ToArray() };
            try
            {
                await _settingsService.SaveAsync(updated, cancellationToken);
            }
            catch (Exception exception)
            {
                if (apiKeyChanged)
                {
                    await RestoreApiKeyBestEffortAsync(profile.Id, previousApiKey);
                }

                return LlmProfileSaveResult.Failure(generalError: $"保存 LLM 配置失败：{exception.Message}");
            }

            _settings = updated;
            await RefreshLlmProfilesAsync(cancellationToken);
            return LlmProfileSaveResult.Success(LlmProfiles.FirstOrDefault(item => item.Id == profile.Id));
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task<LlmProfileSaveResult> DeleteLlmProfileAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            var existing = _settings.LlmProfiles.FirstOrDefault(profile => profile.Id == profileId);
            if (existing is null)
            {
                return LlmProfileSaveResult.Failure(generalError: "要删除的 LLM 配置已不存在。");
            }

            string? previousApiKey;
            try
            {
                previousApiKey = await _llmCredentialStore.GetApiKeyAsync(profileId, cancellationToken)
                    ;
                await _llmCredentialStore.DeleteApiKeyAsync(profileId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                return LlmProfileSaveResult.Failure(
                    generalError: $"删除 LLM API Key 失败：{exception.Message}");
            }

            var updated = _settings with
            {
                LlmProfiles = _settings.LlmProfiles.Where(profile => profile.Id != profileId).ToArray()
            };
            try
            {
                await _settingsService.SaveAsync(updated, cancellationToken);
            }
            catch (Exception exception)
            {
                if (!string.IsNullOrWhiteSpace(previousApiKey))
                {
                    await RestoreApiKeyBestEffortAsync(profileId, previousApiKey);
                }

                return LlmProfileSaveResult.Failure(generalError: $"删除 LLM 配置失败：{exception.Message}");
            }

            _settings = updated;
            await RefreshLlmProfilesAsync(cancellationToken);
            return LlmProfileSaveResult.Success(null);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task RefreshLlmProfilesAsync(CancellationToken cancellationToken)
    {
        var items = new List<LlmProfileListItemViewModel>();
        var credentialReadFailed = false;
        foreach (var profile in _settings.LlmProfiles)
        {
            var hasApiKey = false;
            try
            {
                hasApiKey = !string.IsNullOrWhiteSpace(
                    await _llmCredentialStore.GetApiKeyAsync(profile.Id, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Unable to read LLM credential {profile.Id}: {exception}");
                credentialReadFailed = true;
            }

            items.Add(new LlmProfileListItemViewModel(
                profile.Id,
                profile.Name,
                profile.ApiBase,
                profile.Model,
                profile.BatchSize,
                profile.ThreadCount,
                hasApiKey));
        }

        LlmProfiles.Clear();
        foreach (var item in items)
        {
            LlmProfiles.Add(item);
        }

        OnPropertyChanged(nameof(HasLlmProfiles));
        OnPropertyChanged(nameof(HasNoLlmProfiles));
        if (credentialReadFailed)
        {
            NotifyError("读取 LLM API Key 失败，请检查 Windows 凭据管理器。");
        }
    }

    private async Task RestoreApiKeyBestEffortAsync(Guid profileId, string? previousApiKey)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(previousApiKey))
            {
                await _llmCredentialStore.DeleteApiKeyAsync(profileId, CancellationToken.None);
            }
            else
            {
                await _llmCredentialStore.SaveApiKeyAsync(profileId, previousApiKey, CancellationToken.None)
                    ;
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to restore LLM credential {profileId}: {exception}");
        }
    }

    private void SetThemeSelection(AppThemePreference theme)
    {
        SelectedTheme = theme;
        SelectedThemeIndex = theme switch
        {
            AppThemePreference.Light => 1,
            AppThemePreference.Dark => 2,
            _ => 0
        };
    }

    private void NotifyError(string message) => ErrorNotificationRequested?.Invoke(message);
}
