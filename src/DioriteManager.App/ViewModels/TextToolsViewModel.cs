using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Settings;
using DioriteManager.Application.TextProcessing;
using DioriteManager.Core.Jobs;

namespace DioriteManager.App.ViewModels;

/// <summary>
/// ViewModel for the manual text processing page. Each operation (custom text
/// replacement, punctuation sanitizing, Traditional to Simplified conversion) runs
/// independently against the selected file, then the result can be previewed and
/// saved to a new file.
/// </summary>
public sealed partial class TextToolsViewModel : ObservableObject
{
    private const int PreviewCharacterLimit = 100_000;
    private const string EmptySourceSummary = "未选择文件";

    private enum TextToolOperation
    {
        Replacements,
        Sanitize,
        TraditionalToSimplified
    }

    private readonly SettingsViewModel _settings;
    private readonly IFilePickerService _filePickerService;
    private readonly ITextFileProcessingService _textFileService;
    private TextFileProcessingResult? _result;

    public event Action<string, StatusNotificationSeverity>? NotificationRequested;

    [ObservableProperty]
    public partial string SourceFilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SourceFileSummary { get; set; } = EmptySourceSummary;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string BusyMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasResult { get; set; }

    [ObservableProperty]
    public partial string ResultPreview { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResultSummary { get; set; } = string.Empty;

    public bool HasSourceFile => !string.IsNullOrEmpty(SourceFilePath);
    public string SourceFileToolTip => HasSourceFile ? SourceFilePath : "尚未选择文件";
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool CanPickFile => !IsBusy;
    public bool CanEditRules => !IsBusy;
    public bool CanRunReplacements => HasSourceFile && !IsBusy && _settings.TextReplacementRuleCount > 0;
    public bool CanRunSanitize => HasSourceFile && !IsBusy;
    public bool CanRunConversion => HasSourceFile && !IsBusy;
    public bool CanSaveResult => HasResult && !IsBusy;
    public bool ShowEmptyResultState => !HasResult && !IsBusy;
    public bool ShowProcessingState => IsBusy && !HasResult;
    public string PickFileButtonText => HasSourceFile ? "更换文件…" : "选择文件…";
    public string ResultStatusText => IsBusy ? BusyMessage : ResultSummary;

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

    partial void OnSourceFilePathChanged(string value)
    {
        OnPropertyChanged(nameof(HasSourceFile));
        OnPropertyChanged(nameof(SourceFileToolTip));
        OnPropertyChanged(nameof(PickFileButtonText));
        ClearResult();
        ErrorMessage = string.Empty;
        NotifyStateChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(ResultStatusText));
        NotifyStateChanged();
    }

    partial void OnHasResultChanged(bool value) => NotifyStateChanged();
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnBusyMessageChanged(string value) => OnPropertyChanged(nameof(ResultStatusText));
    partial void OnResultSummaryChanged(string value) => OnPropertyChanged(nameof(ResultStatusText));

    [RelayCommand]
    private async Task PickFileAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = string.Empty;
        try
        {
            var path = await _filePickerService.PickTextFileForOpenAsync();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            SourceFileSummary = BuildSourceSummary(path);
            ClearResult();
            SourceFilePath = path;
            NotifyStateChanged();
        }
        catch (Exception exception)
        {
            ErrorMessage = $"无法选择文件：{exception.Message}";
        }
    }

    [RelayCommand]
    private Task RunReplacementsAsync() => RunOperationAsync(TextToolOperation.Replacements);

    [RelayCommand]
    private Task RunSanitizeAsync() => RunOperationAsync(TextToolOperation.Sanitize);

    [RelayCommand]
    private Task RunConversionAsync() => RunOperationAsync(TextToolOperation.TraditionalToSimplified);

    private async Task RunOperationAsync(TextToolOperation operation)
    {
        if (IsBusy || !HasSourceFile)
        {
            return;
        }

        TranslationPostProcessingOptions options;
        IReadOnlyList<TextReplacementRule>? rules = null;
        string operationName;
        string busyMessage;
        switch (operation)
        {
            case TextToolOperation.Replacements:
                if (_settings.TextReplacementRuleCount == 0)
                {
                    return;
                }

                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: true,
                    ApplySanitize: false,
                    ConvertTraditionalToSimplified: false);
                rules = _settings.GetTextReplacementRules();
                operationName = "自定义文本替换";
                busyMessage = "正在替换文本…";
                break;
            case TextToolOperation.Sanitize:
                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: false,
                    ApplySanitize: true,
                    ConvertTraditionalToSimplified: false);
                operationName = "标点清洗";
                busyMessage = "正在清洗标点…";
                break;
            case TextToolOperation.TraditionalToSimplified:
                options = new TranslationPostProcessingOptions(
                    ApplyCustomReplacements: false,
                    ApplySanitize: false,
                    ConvertTraditionalToSimplified: true);
                operationName = "繁体转简体";
                busyMessage = "正在转换繁简体…";
                break;
            default:
                return;
        }

        var sourcePath = SourceFilePath;
        ErrorMessage = string.Empty;
        ClearResult();
        BusyMessage = busyMessage;
        IsBusy = true;
        try
        {
            var result = await _textFileService.ProcessAsync(sourcePath, options, rules);
            _result = result;
            var summary = result.ChangedLineCount == 0
                ? $"{operationName} · {result.LineCount} 行 · 无变化"
                : $"{operationName} · {result.LineCount} 行 · 修改 {result.ChangedLineCount} 行";
            var preview = BuildPreview(result.ProcessedText, out var truncated);
            if (truncated)
            {
                summary += $" · 预览前 {PreviewCharacterLimit:N0} 字符";
            }

            ResultPreview = preview;
            ResultSummary = summary;
            HasResult = true;
        }
        catch (InvalidDataException exception)
        {
            ErrorMessage = exception.Message;
        }
        catch (FileNotFoundException exception)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(exception.Message) ? "找不到要处理的文件。" : exception.Message;
        }
        catch (UnauthorizedAccessException exception)
        {
            ErrorMessage = $"无法读取文件：{exception.Message}";
        }
        catch (IOException exception)
        {
            ErrorMessage = $"读取文件失败：{exception.Message}";
        }
        catch (Exception exception)
        {
            ErrorMessage = $"处理文件失败：{exception.Message}";
        }
        finally
        {
            BusyMessage = string.Empty;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveResultAsync()
    {
        if (!CanSaveResult || _result is null)
        {
            return;
        }

        var sourcePath = SourceFilePath;
        var extension = Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".txt";
        }

        var suggestedName = $"{Path.GetFileNameWithoutExtension(sourcePath)}_处理后";
        var result = _result;

        ErrorMessage = string.Empty;
        BusyMessage = "正在保存…";
        IsBusy = true;
        try
        {
            var outputPath = await _filePickerService.PickTextFileForSaveAsync(suggestedName, extension);
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return;
            }

            await _textFileService.SaveAsync(
                outputPath,
                result.ProcessedText,
                result.EncodingName,
                result.EmitBom);
            NotificationRequested?.Invoke(
                $"已保存处理结果：{Path.GetFileName(outputPath)}",
                StatusNotificationSeverity.Success);
        }
        catch (UnauthorizedAccessException exception)
        {
            ErrorMessage = $"无法写入文件：{exception.Message}";
        }
        catch (IOException exception)
        {
            ErrorMessage = $"保存文件失败：{exception.Message}";
        }
        catch (Exception exception)
        {
            ErrorMessage = $"保存文件失败：{exception.Message}";
        }
        finally
        {
            BusyMessage = string.Empty;
            IsBusy = false;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.TextReplacementRulesDescription))
        {
            return;
        }

        if (HasResult)
        {
            ClearResult();
        }

        NotifyStateChanged();
    }

    private void ClearResult()
    {
        _result = null;
        HasResult = false;
        ResultPreview = string.Empty;
        ResultSummary = string.Empty;
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(CanPickFile));
        OnPropertyChanged(nameof(CanEditRules));
        OnPropertyChanged(nameof(CanRunReplacements));
        OnPropertyChanged(nameof(CanRunSanitize));
        OnPropertyChanged(nameof(CanRunConversion));
        OnPropertyChanged(nameof(CanSaveResult));
        OnPropertyChanged(nameof(ShowEmptyResultState));
        OnPropertyChanged(nameof(ShowProcessingState));
    }

    private static string BuildSourceSummary(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return $"找不到文件：{path}";
            }

            return $"{Path.GetFileName(path)} · {FormatSize(info.Length)}";
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to inspect selected text file: {exception}");
            return Path.GetFileName(path);
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024d * 1024d):0.##} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };

    private static string BuildPreview(string text, out bool truncated)
    {
        truncated = text.Length > PreviewCharacterLimit;
        if (!truncated)
        {
            return text;
        }

        var length = PreviewCharacterLimit;
        if (char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length];
    }
}
