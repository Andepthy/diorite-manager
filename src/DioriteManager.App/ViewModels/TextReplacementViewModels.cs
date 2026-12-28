using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

public sealed record TextReplacementListItemViewModel(string Source, string Replacement)
{
    public string ReplacementSummary => string.IsNullOrEmpty(Replacement) ? "删除匹配文本" : $"替换为：{Replacement}";
    public string EditAutomationName => $"编辑文本替换：{Source}";
    public string DeleteAutomationName => $"删除文本替换：{Source}";
}

public sealed record TextReplacementEditRequest(
    string? OriginalSource,
    string Source,
    string Replacement);

public sealed record TextReplacementSaveResult(
    bool IsSuccess,
    IReadOnlyDictionary<string, string> FieldErrors,
    string? GeneralError)
{
    public static TextReplacementSaveResult Success() =>
        new(true, new Dictionary<string, string>(), null);

    public static TextReplacementSaveResult Failure(
        IReadOnlyDictionary<string, string>? fieldErrors = null,
        string? generalError = null) =>
        new(false, fieldErrors ?? new Dictionary<string, string>(), generalError);
}

public sealed partial class TextReplacementRuleEditorViewModel : ObservableObject
{
    private readonly SettingsViewModel _settings;
    private readonly string? _editingSource;

    public bool IsEditMode => _editingSource is not null;

    public string DialogTitle => IsEditMode ? "编辑替换词条" : "添加替换词条";

    public string PrimaryButtonText => IsEditMode ? "保存" : "添加";

    [ObservableProperty]
    public partial string Source { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Replacement { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SourceError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplacementError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    public bool HasSourceError => !string.IsNullOrEmpty(SourceError);
    public bool HasReplacementError => !string.IsNullOrEmpty(ReplacementError);
    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);

    public TextReplacementRuleEditorViewModel(SettingsViewModel settings, TextReplacementRule? existing)
    {
        _settings = settings;
        _editingSource = existing?.Source;
        if (existing is not null)
        {
            Source = existing.Source;
            Replacement = existing.Replacement;
        }
    }

    partial void OnSourceChanged(string value)
    {
        SourceError = string.Empty;
        GeneralError = string.Empty;
    }

    partial void OnReplacementChanged(string value)
    {
        ReplacementError = string.Empty;
        GeneralError = string.Empty;
    }

    partial void OnSourceErrorChanged(string value) => OnPropertyChanged(nameof(HasSourceError));
    partial void OnReplacementErrorChanged(string value) => OnPropertyChanged(nameof(HasReplacementError));
    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        var rule = TextReplacementRuleValidation.Normalize(new TextReplacementRule(Source, Replacement));
        var errors = TextReplacementRuleValidation.Validate(rule);
        if (errors.Count > 0)
        {
            ApplyFieldErrors(errors);
            return false;
        }

        try
        {
            var result = await _settings.SaveTextReplacementRuleAsync(
                new TextReplacementEditRequest(_editingSource, rule.Source, rule.Replacement),
                cancellationToken);
            if (!result.IsSuccess)
            {
                ApplyFieldErrors(result.FieldErrors);
                GeneralError = result.GeneralError ?? "保存替换词条失败。";
                return false;
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            GeneralError = $"保存替换词条失败：{exception.Message}";
            return false;
        }
    }

    private void ApplyFieldErrors(IReadOnlyDictionary<string, string> errors)
    {
        SourceError = errors.GetValueOrDefault(TextReplacementRuleValidation.SourceField, string.Empty);
        ReplacementError = errors.GetValueOrDefault(TextReplacementRuleValidation.ReplacementField, string.Empty);
    }

    private void ClearErrors()
    {
        SourceError = string.Empty;
        ReplacementError = string.Empty;
        GeneralError = string.Empty;
    }
}
