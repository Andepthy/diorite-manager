using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Settings;
using DioriteManager.Application.TextProcessing;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// ViewModel for the manual text processing page. Three independent rows
/// (custom text replacement, punctuation sanitizing, Traditional to Simplified)
/// each pick a file and run that single operation directly, backing up the
/// original to "{source}.bak" and replacing the source with the result.
/// </summary>
public sealed partial class TextToolsViewModel : ObservableObject
{
    private enum TextToolOperation
    {
        Replacements,
        Sanitize,
        TraditionalToSimplified
    }

    private readonly SettingsViewModel _settings;
    private readonly IFilePickerService _filePickerService;
    private readonly ITextFileProcessingService _textFileService;

    public event Action<string, StatusNotificationSeverity>? NotificationRequested;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool CanRunReplacements => !IsBusy && _settings.TextReplacementRuleCount > 0;
    public bool CanRunSanitize => !IsBusy;
    public bool CanRunConversion => !IsBusy;

    public TextToolsViewModel(
        SettingsViewModel settings,
        IFilePickerService filePickerService,
        ITextFileProcessingService textFileService)
    {
        _settings = settings;
        _filePickerService = filePickerService;
        _textFileService = textFileService;
        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    partial void OnIsBusyChanged(bool value) => NotifyStateChanged();

    [RelayCommand]
    private Task RunReplacementsAsync() => RunOperationAsync(TextToolOperation.Replacements);

    [RelayCommand]
    private Task RunSanitizeAsync() => RunOperationAsync(TextToolOperation.Sanitize);

    [RelayCommand]
    private Task RunConversionAsync() => RunOperationAsync(TextToolOperation.TraditionalToSimplified);

    private async Task RunOperationAsync(TextToolOperation operation)
    {
        if (IsBusy)
        {
            return;
        }

        TranslationPostProcessingOptions options;
        IReadOnlyList<TextReplacementRule>? rules = null;
        string operationName;
        switch (operation)
        {
            case TextToolOperation.Replacements:
                if (!CanRunReplacements)
                {
                    return;
                }

                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: true,
                    ApplySanitize: false,
                    ConvertTraditionalToSimplified: false);
                rules = _settings.GetTextReplacementRules();
                operationName = "自定义替换";
                break;
            case TextToolOperation.Sanitize:
                if (!CanRunSanitize)
                {
                    return;
                }

                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: false,
                    ApplySanitize: true,
                    ConvertTraditionalToSimplified: false);
                operationName = "标点清洗";
                break;
            case TextToolOperation.TraditionalToSimplified:
                if (!CanRunConversion)
                {
                    return;
                }

                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: false,
                    ApplySanitize: false,
                    ConvertTraditionalToSimplified: true);
                operationName = "繁体转简体";
                break;
            default:
                return;
        }

        string? sourcePath;
        try
        {
            sourcePath = await _filePickerService.PickTextFileForOpenAsync();
        }
        catch (Exception exception)
        {
            NotificationRequested?.Invoke($"选择文件失败：{exception.Message}", StatusNotificationSeverity.Error);
            return;
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _textFileService.ProcessAsync(sourcePath, options, rules);
            await _textFileService.SaveInPlaceAsync(
                sourcePath,
                result.ProcessedText,
                result.EncodingName,
                result.EmitBom);
            NotificationRequested?.Invoke(
                $"{operationName}完成：{Path.GetFileName(sourcePath)}（备份 .bak）",
                StatusNotificationSeverity.Success);
        }
        catch (InvalidDataException exception)
        {
            NotifyError(operationName, exception.Message);
        }
        catch (FileNotFoundException exception)
        {
            NotifyError(operationName, string.IsNullOrWhiteSpace(exception.Message) ? "找不到文件" : exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            NotifyError(operationName, $"权限不足：{exception.Message}");
        }
        catch (IOException exception)
        {
            NotifyError(operationName, exception.Message);
        }
        catch (Exception exception)
        {
            NotifyError(operationName, exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void NotifyError(string operationName, string message) =>
        NotificationRequested?.Invoke($"{operationName}失败：{message}", StatusNotificationSeverity.Error);

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.TextReplacementRulesDescription))
        {
            NotifyStateChanged();
        }
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(CanRunReplacements));
        OnPropertyChanged(nameof(CanRunSanitize));
        OnPropertyChanged(nameof(CanRunConversion));
    }
}
