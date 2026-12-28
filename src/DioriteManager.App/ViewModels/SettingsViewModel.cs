using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed record ThemeOption(AppThemePreference Value, string Label);

/// <summary>
/// ViewModel for locally stored application preferences. Changes are validated and
/// persisted automatically after a short debounce; there is no separate save step.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly TimeSpan AutoSaveDelay = TimeSpan.FromMilliseconds(450);

    private readonly IAppSettingsService _settingsService;
    private readonly IFilePickerService _filePickerService;
    private readonly IThemeApplier _themeApplier;
    private readonly IExternalUriLauncher _externalUriLauncher;
    private readonly ILlmConnectionChecker _llmConnectionChecker;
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
    public partial double LlmBatchSize { get; set; } = LlmTranslationSettingsValidation.DefaultBatchSize;

    [ObservableProperty]
    public partial double LlmThreadCount { get; set; } = LlmTranslationSettingsValidation.DefaultThreadCount;

    [ObservableProperty]
    public partial AppThemePreference SelectedTheme { get; set; } = AppThemePreference.System;

    [ObservableProperty]
    public partial bool TaskCompletionNotificationEnabled { get; set; } = true;

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    [ObservableProperty]
    public partial string YtDlpPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FasterWhisperPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VideoCaptionerPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LlmBatchSizeError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LlmThreadCountError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TextReplacementRulesError { get; set; } = string.Empty;

    public ObservableCollection<LlmProfileListItemViewModel> LlmProfiles { get; } = [];

    public ObservableCollection<TextReplacementListItemViewModel> TextReplacementRules { get; } = [];

    public bool HasYtDlpPathError => !string.IsNullOrEmpty(YtDlpPathError);
    public bool HasFasterWhisperPathError => !string.IsNullOrEmpty(FasterWhisperPathError);
    public bool HasVideoCaptionerPathError => !string.IsNullOrEmpty(VideoCaptionerPathError);
    public bool HasLlmBatchSizeError => !string.IsNullOrEmpty(LlmBatchSizeError);
    public bool HasLlmThreadCountError => !string.IsNullOrEmpty(LlmThreadCountError);
    public bool HasTextReplacementRulesError => !string.IsNullOrEmpty(TextReplacementRulesError);
    public string LlmBatchSizeText => Math.Round(LlmBatchSize).ToString("0");
    public string LlmThreadCountText => Math.Round(LlmThreadCount).ToString("0");
    public bool HasLlmProfiles => LlmProfiles.Count > 0;
    public bool HasNoLlmProfiles => LlmProfiles.Count == 0;
    public bool HasTextReplacementRules => TextReplacementRules.Count > 0;
    public bool HasNoTextReplacementRules => TextReplacementRules.Count == 0;
    public string TextReplacementRulesDescription => HasNoTextReplacementRules
        ? "还没有替换词条"
        : "按列表顺序替换翻译字幕中的文本";
    public string LlmProfilesDescription => HasNoLlmProfiles
        ? "还没有 LLM 配置"
        : "字幕翻译使用的 API 配置";

    /// <summary>Shows the full tool path on hover; falls back to the PATH hint when empty.</summary>
    public string YtDlpPathToolTip => string.IsNullOrEmpty(YtDlpPath) ? "留空则从 PATH 调用" : YtDlpPath;

    public string FasterWhisperPathToolTip =>
        string.IsNullOrEmpty(FasterWhisperPath) ? "留空则从 PATH 调用" : FasterWhisperPath;

    public string VideoCaptionerPathToolTip =>
        string.IsNullOrEmpty(VideoCaptionerPath) ? "留空则从 PATH 调用" : VideoCaptionerPath;

    // Read the version the build stamped from the project file instead of keeping a literal in sync.
    public string AboutVersionText { get; } = $"Diorite Manager {FormatVersion()}";
    public string AboutCopyrightText => "© 2026 Andepthy. 保留所有权利。";

    /// <summary>Requests the window's error notification. Routine saves stay silent.</summary>
    public event Action<string>? ErrorNotificationRequested;

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFilePickerService filePickerService,
        IThemeApplier themeApplier,
        IExternalUriLauncher externalUriLauncher,
        ILlmConnectionChecker llmConnectionChecker)
    {
        _settingsService = settingsService;
        _filePickerService = filePickerService;
        _themeApplier = themeApplier;
        _externalUriLauncher = externalUriLauncher;
        _llmConnectionChecker = llmConnectionChecker;
    }

    private static string FormatVersion()
    {
        var version = typeof(SettingsViewModel).Assembly.GetName().Version;
        return version is null ? "1.0.0" : version.Build >= 0 ? version.ToString(3) : version.ToString(2);
    }

    partial void OnYtDlpPathChanged(string value)
    {
        YtDlpPathError = string.Empty;
        OnPropertyChanged(nameof(YtDlpPathToolTip));
        ScheduleAutoSave();
    }

    partial void OnFasterWhisperPathChanged(string value)
    {
        FasterWhisperPathError = string.Empty;
        OnPropertyChanged(nameof(FasterWhisperPathToolTip));
        ScheduleAutoSave();
    }

    partial void OnVideoCaptionerPathChanged(string value)
    {
        VideoCaptionerPathError = string.Empty;
        OnPropertyChanged(nameof(VideoCaptionerPathToolTip));
        ScheduleAutoSave();
    }

    partial void OnLlmBatchSizeChanged(double value)
    {
        LlmBatchSizeError = string.Empty;
        OnPropertyChanged(nameof(LlmBatchSizeText));
        ScheduleAutoSave();
    }

    partial void OnLlmThreadCountChanged(double value)
    {
        LlmThreadCountError = string.Empty;
        OnPropertyChanged(nameof(LlmThreadCountText));
        ScheduleAutoSave();
    }

    partial void OnYtDlpPathErrorChanged(string value) => OnPropertyChanged(nameof(HasYtDlpPathError));
    partial void OnFasterWhisperPathErrorChanged(string value) => OnPropertyChanged(nameof(HasFasterWhisperPathError));
    partial void OnVideoCaptionerPathErrorChanged(string value) => OnPropertyChanged(nameof(HasVideoCaptionerPathError));
    partial void OnLlmBatchSizeErrorChanged(string value) => OnPropertyChanged(nameof(HasLlmBatchSizeError));
    partial void OnLlmThreadCountErrorChanged(string value) => OnPropertyChanged(nameof(HasLlmThreadCountError));
    partial void OnTextReplacementRulesErrorChanged(string value) =>
        OnPropertyChanged(nameof(HasTextReplacementRulesError));

    partial void OnTaskCompletionNotificationEnabledChanged(bool value) => ScheduleAutoSave();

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
            RefreshLlmProfiles();
            RefreshTextReplacementRules();
            TextReplacementRulesError = string.Empty;
            _themeApplier.Apply(settings.Theme);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Apply(AppSettings.Default);
            RefreshLlmProfiles();
            RefreshTextReplacementRules();
            TextReplacementRulesError = string.Empty;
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
                LlmBatchSize = (int)Math.Round(LlmBatchSize),
                LlmThreadCount = (int)Math.Round(LlmThreadCount),
                Theme = SelectedTheme,
                TaskCompletionNotificationEnabled = TaskCompletionNotificationEnabled,
                TextReplacementRules = _settings.TextReplacementRules
            });
            var errors = SettingsValidation.Validate(settings);
            YtDlpPathError = errors.GetValueOrDefault(SettingsValidation.YtDlpPathField, string.Empty);
            FasterWhisperPathError = errors.GetValueOrDefault(SettingsValidation.FasterWhisperPathField, string.Empty);
            VideoCaptionerPathError = errors.GetValueOrDefault(SettingsValidation.VideoCaptionerPathField, string.Empty);
            LlmBatchSizeError = errors.GetValueOrDefault(LlmTranslationSettingsValidation.BatchSizeField, string.Empty);
            LlmThreadCountError = errors.GetValueOrDefault(LlmTranslationSettingsValidation.ThreadCountField, string.Empty);
            TextReplacementRulesError = errors.GetValueOrDefault(SettingsValidation.TextReplacementRulesField, string.Empty);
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
        _settings = settings with { TextReplacementRules = settings.TextReplacementRules ?? [] };
        YtDlpPath = settings.YtDlpPath ?? string.Empty;
        FasterWhisperPath = settings.FasterWhisperPath ?? string.Empty;
        VideoCaptionerPath = settings.VideoCaptionerPath ?? string.Empty;
        LlmBatchSize = settings.LlmBatchSize;
        LlmThreadCount = settings.LlmThreadCount;
        TaskCompletionNotificationEnabled = settings.TaskCompletionNotificationEnabled;
        SetThemeSelection(settings.Theme);
    }

    public IReadOnlyList<LlmTranslationProfileOption> GetTranslationProfileOptions() =>
        LlmProfiles
            .Where(profile => profile.HasApiKey)
            .Select(profile => new LlmTranslationProfileOption(
                profile.Id,
                profile.Name,
                profile.Model))
            .ToList();

    public TextReplacementRuleEditorViewModel CreateTextReplacementEditor(string? originalSource = null)
    {
        var existing = originalSource is null
            ? null
            : _settings.TextReplacementRules.FirstOrDefault(rule => rule.Source == originalSource);
        return new TextReplacementRuleEditorViewModel(this, existing);
    }

    public async Task<TextReplacementSaveResult> SaveTextReplacementRuleAsync(
        TextReplacementEditRequest request,
        CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            var normalized = TextReplacementRuleValidation.Normalize(
                new TextReplacementRule(request.Source, request.Replacement));
            var errors = TextReplacementRuleValidation.Validate(normalized).ToDictionary();
            if (request.OriginalSource is not null &&
                !_settings.TextReplacementRules.Any(rule => rule.Source == request.OriginalSource))
            {
                return TextReplacementSaveResult.Failure(generalError: "要编辑的替换词条已不存在，请刷新后重试。");
            }

            if (_settings.TextReplacementRules.Any(rule =>
                    rule.Source == normalized.Source &&
                    !string.Equals(rule.Source, request.OriginalSource, StringComparison.Ordinal)))
            {
                errors[TextReplacementRuleValidation.SourceField] = "已存在使用相同原文的替换词条。";
            }

            if (errors.Count > 0)
            {
                return TextReplacementSaveResult.Failure(errors);
            }

            var rules = _settings.TextReplacementRules.ToList();
            var existingIndex = rules.FindIndex(rule => rule.Source == request.OriginalSource);
            if (existingIndex >= 0)
            {
                rules[existingIndex] = normalized;
            }
            else
            {
                rules.Add(normalized);
            }

            if (rules.Count > TextReplacementRuleValidation.MaxRuleCount)
            {
                return TextReplacementSaveResult.Failure(
                    fieldErrors: new Dictionary<string, string>
                    {
                        [TextReplacementRuleValidation.SourceField] =
                            $"替换词条不能超过 {TextReplacementRuleValidation.MaxRuleCount} 条。"
                    });
            }

            var ruleSetError = TextReplacementRuleValidation.ValidateRuleSet(rules);
            if (ruleSetError is not null)
            {
                return TextReplacementSaveResult.Failure(generalError: ruleSetError);
            }

            var updated = _settings with { TextReplacementRules = rules.ToArray() };
            try
            {
                await _settingsService.SaveAsync(updated, cancellationToken);
            }
            catch (Exception exception)
            {
                return TextReplacementSaveResult.Failure(generalError: $"保存替换词条失败：{exception.Message}");
            }

            _settings = updated;
            TextReplacementRulesError = string.Empty;
            RefreshTextReplacementRules();
            return TextReplacementSaveResult.Success();
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task<TextReplacementSaveResult> DeleteTextReplacementRuleAsync(
        string source,
        CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            if (!_settings.TextReplacementRules.Any(rule => rule.Source == source))
            {
                return TextReplacementSaveResult.Failure(generalError: "要删除的替换词条已不存在，请刷新后重试。");
            }

            var updated = _settings with
            {
                TextReplacementRules = _settings.TextReplacementRules
                    .Where(rule => rule.Source != source)
                    .ToArray()
            };
            try
            {
                await _settingsService.SaveAsync(updated, cancellationToken);
            }
            catch (Exception exception)
            {
                return TextReplacementSaveResult.Failure(generalError: $"删除替换词条失败：{exception.Message}");
            }

            _settings = updated;
            TextReplacementRulesError = string.Empty;
            RefreshTextReplacementRules();
            return TextReplacementSaveResult.Success();
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void RefreshTextReplacementRules()
    {
        TextReplacementRules.Clear();
        foreach (var rule in _settings.TextReplacementRules)
        {
            TextReplacementRules.Add(new TextReplacementListItemViewModel(rule.Source, rule.Replacement));
        }

        OnPropertyChanged(nameof(HasTextReplacementRules));
        OnPropertyChanged(nameof(HasNoTextReplacementRules));
        OnPropertyChanged(nameof(TextReplacementRulesDescription));
    }

    public LlmProfileEditorViewModel CreateLlmProfileEditor(Guid? profileId = null)
    {
        var existing = profileId is { } id
            ? _settings.LlmProfiles.FirstOrDefault(profile => profile.Id == id)
            : null;
        var hasApiKey = existing is not null &&
                        LlmProfiles.Any(profile => profile.Id == existing.Id && profile.HasApiKey);
        return new LlmProfileEditorViewModel(this, _llmConnectionChecker, existing, hasApiKey);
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
                ApiKey = string.IsNullOrWhiteSpace(request.ApiKey)
                    ? existing?.ApiKey ?? string.Empty
                    : request.ApiKey
            });
            var errors = LlmProfileValidation.Validate(profile).ToDictionary();
            if (string.IsNullOrWhiteSpace(profile.ApiKey))
            {
                errors[LlmProfileValidation.ApiKeyField] = "请填写 API Key。";
            }
            else if (LlmProfileValidation.ValidateApiKey(profile.ApiKey, required: true) is { } apiKeyError)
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
                return LlmProfileSaveResult.Failure(generalError: $"保存 LLM 配置失败：{exception.Message}");
            }

            _settings = updated;
            RefreshLlmProfiles();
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
                return LlmProfileSaveResult.Failure(generalError: $"删除 LLM 配置失败：{exception.Message}");
            }

            _settings = updated;
            RefreshLlmProfiles();
            return LlmProfileSaveResult.Success(null);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void RefreshLlmProfiles()
    {
        var items = _settings.LlmProfiles
            .Select(profile => new LlmProfileListItemViewModel(
                profile.Id,
                profile.Name,
                profile.ApiBase,
                profile.Model,
                !string.IsNullOrWhiteSpace(profile.ApiKey)))
            .ToList();

        LlmProfiles.Clear();
        foreach (var item in items)
        {
            LlmProfiles.Add(item);
        }

        OnPropertyChanged(nameof(HasLlmProfiles));
        OnPropertyChanged(nameof(HasNoLlmProfiles));
        OnPropertyChanged(nameof(LlmProfilesDescription));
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
