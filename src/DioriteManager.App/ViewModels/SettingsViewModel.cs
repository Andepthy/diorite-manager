using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed record ThemeOption(AppThemePreference Value, string Label);

/// <summary>
/// ViewModel for local-only, non-secret application preferences.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IAppSettingsService _settingsService;
    private readonly IFilePickerService _filePickerService;
    private readonly IThemeApplier _themeApplier;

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

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsStatusError { get; set; }

    [ObservableProperty]
    public partial bool IsStatusOpen { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasYtDlpPathError => !string.IsNullOrEmpty(YtDlpPathError);
    public bool HasFasterWhisperPathError => !string.IsNullOrEmpty(FasterWhisperPathError);
    public string AboutVersionText => "Diorite Manager 0.0.1";
    public string AboutAuthorText => "Made by Andepthy";

    public SettingsViewModel(
        IAppSettingsService settingsService,
        IFilePickerService filePickerService,
        IThemeApplier themeApplier)
    {
        _settingsService = settingsService;
        _filePickerService = filePickerService;
        _themeApplier = themeApplier;
    }

    partial void OnYtDlpPathChanged(string value)
    {
        YtDlpPathError = string.Empty;
        IsStatusOpen = false;
    }

    partial void OnFasterWhisperPathChanged(string value)
    {
        FasterWhisperPathError = string.Empty;
        IsStatusOpen = false;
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
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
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
            ShowError($"读取设置失败：{exception.Message}");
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
            ShowError($"无法选择 yt-dlp 文件：{exception.Message}");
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
            ShowError($"无法选择 faster-whisper-xxl 文件：{exception.Message}");
        }
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SaveAsync()
    {
        if (IsSaving)
        {
            return;
        }

        ClearErrors();
        var settings = SettingsValidation.Normalize(new AppSettings
        {
            YtDlpPath = YtDlpPath,
            FasterWhisperPath = FasterWhisperPath,
            Theme = SelectedTheme
        });
        var errors = SettingsValidation.Validate(settings);
        if (errors.TryGetValue(SettingsValidation.YtDlpPathField, out var ytDlpError))
        {
            YtDlpPathError = ytDlpError;
        }

        if (errors.TryGetValue(SettingsValidation.FasterWhisperPathField, out var whisperError))
        {
            FasterWhisperPathError = whisperError;
        }

        if (errors.Count > 0)
        {
            return;
        }

        IsSaving = true;
        try
        {
            await _settingsService.SaveAsync(settings);
            _themeApplier.Apply(settings.Theme);
            YtDlpPath = settings.YtDlpPath ?? string.Empty;
            FasterWhisperPath = settings.FasterWhisperPath ?? string.Empty;
            SetThemeSelection(settings.Theme);
            ShowInfo("设置已保存。");
        }
        catch (Exception exception)
        {
            ShowError($"保存设置失败：{exception.Message}");
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void DismissStatus() => IsStatusOpen = false;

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

    private void ClearErrors()
    {
        YtDlpPathError = string.Empty;
        FasterWhisperPathError = string.Empty;
        IsStatusOpen = false;
    }

    private void ShowInfo(string message)
    {
        StatusMessage = message;
        IsStatusError = false;
        IsStatusOpen = true;
    }

    private void ShowError(string message)
    {
        StatusMessage = message;
        IsStatusError = true;
        IsStatusOpen = true;
    }
}
