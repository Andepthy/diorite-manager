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
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _autoSaveCancellation;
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
    public partial AppThemePreference SelectedTheme { get; set; } = AppThemePreference.System;

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    [ObservableProperty]
    public partial string YtDlpPathError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FasterWhisperPathError { get; set; } = string.Empty;

    public bool HasYtDlpPathError => !string.IsNullOrEmpty(YtDlpPathError);
    public bool HasFasterWhisperPathError => !string.IsNullOrEmpty(FasterWhisperPathError);
    public string AboutVersionText => "Diorite Manager 1.0.0.2";
    public string AboutCopyrightText => "© 2026 Andepthy. 保留所有权利。";

    /// <summary>Requests the window's error notification. Routine saves stay silent.</summary>
    public event Action<string>? ErrorNotificationRequested;

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFilePickerService filePickerService,
        IThemeApplier themeApplier,
        IExternalUriLauncher externalUriLauncher)
    {
        _settingsService = settingsService;
        _filePickerService = filePickerService;
        _themeApplier = themeApplier;
        _externalUriLauncher = externalUriLauncher;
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

    partial void OnYtDlpPathErrorChanged(string value) => OnPropertyChanged(nameof(HasYtDlpPathError));
    partial void OnFasterWhisperPathErrorChanged(string value) => OnPropertyChanged(nameof(HasFasterWhisperPathError));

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
            _themeApplier.Apply(settings.Theme);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Apply(AppSettings.Default);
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
                Theme = SelectedTheme
            });
            var errors = SettingsValidation.Validate(settings);
            YtDlpPathError = errors.GetValueOrDefault(SettingsValidation.YtDlpPathField, string.Empty);
            FasterWhisperPathError = errors.GetValueOrDefault(SettingsValidation.FasterWhisperPathField, string.Empty);
            if (errors.Count > 0)
            {
                return;
            }

            await _settingsService.SaveAsync(settings);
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
        YtDlpPath = settings.YtDlpPath ?? string.Empty;
        FasterWhisperPath = settings.FasterWhisperPath ?? string.Empty;
        SetThemeSelection(settings.Theme);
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
