using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Settings;

namespace DioriteManager.App.ViewModels;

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

/// <summary>One row in the replacement rule manager dialog.</summary>
public sealed partial class TextReplacementRuleItemViewModel : ObservableObject
{
    public TextReplacementRuleItemViewModel(TextReplacementRule rule)
    {
        Source = rule.Source;
        Replacement = rule.Replacement;
    }

    public string Source { get; }
    public string Replacement { get; }

    public string ReplacementDisplay => string.IsNullOrEmpty(Replacement) ? "删除" : Replacement;
    public string ReplacementToolTip => string.IsNullOrEmpty(Replacement)
        ? "留空表示删除匹配文本"
        : Replacement;
    public string EditAutomationName => $"编辑文本替换：{Source}";
    public string DeleteAutomationName => $"删除文本替换：{Source}";

    [ObservableProperty]
    public partial bool IsEditing { get; set; }
}

/// <summary>
/// ViewModel for the replacement rule manager dialog. All rules are shown in the
/// dialog itself, where they can be added, edited and deleted inline.
/// </summary>
public sealed partial class TextReplacementRulesViewModel : ObservableObject
{
    private readonly SettingsViewModel _settings;
    private string? _editingSource;

    public TextReplacementRulesViewModel(SettingsViewModel settings)
    {
        _settings = settings;
        ReloadRules();
    }

    public ObservableCollection<TextReplacementRuleItemViewModel> Rules { get; } = [];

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
    public bool HasRules => Rules.Count > 0;
    public bool HasNoRules => Rules.Count == 0;
    public bool IsEditing => _editingSource is not null;
    public string SubmitButtonText => IsEditing ? "保存" : "添加";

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

    public void BeginEdit(TextReplacementRuleItemViewModel item)
    {
        ClearErrors();
        _editingSource = item.Source;
        Source = item.Source;
        Replacement = item.Replacement;
        foreach (var rule in Rules)
        {
            rule.IsEditing = ReferenceEquals(rule, item);
        }

        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(SubmitButtonText));
    }

    public void CancelEdit() => ResetForm();

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        try
        {
            var result = await _settings.SaveTextReplacementRuleAsync(
                new TextReplacementEditRequest(_editingSource, Source, Replacement),
                cancellationToken);
            if (!result.IsSuccess)
            {
                ApplyFieldErrors(result.FieldErrors);
                GeneralError = result.GeneralError ?? string.Empty;
                return false;
            }

            ResetForm();
            ReloadRules();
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

    public async Task<bool> DeleteAsync(TextReplacementRuleItemViewModel item)
    {
        ClearErrors();
        try
        {
            var result = await _settings.DeleteTextReplacementRuleAsync(item.Source);
            if (!result.IsSuccess)
            {
                GeneralError = result.GeneralError ?? "删除替换词条失败。";
                return false;
            }

            if (_editingSource == item.Source)
            {
                ResetForm();
            }

            ReloadRules();
            return true;
        }
        catch (Exception exception)
        {
            GeneralError = $"删除替换词条失败：{exception.Message}";
            return false;
        }
    }

    private void ReloadRules()
    {
        Rules.Clear();
        foreach (var rule in _settings.GetTextReplacementRules())
        {
            Rules.Add(new TextReplacementRuleItemViewModel(rule));
        }

        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(HasNoRules));
    }

    private void ResetForm()
    {
        _editingSource = null;
        Source = string.Empty;
        Replacement = string.Empty;
        ClearErrors();
        foreach (var rule in Rules)
        {
            rule.IsEditing = false;
        }

        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(SubmitButtonText));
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
