using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Templates;
using DioriteManager.Core.Templates;

namespace DioriteManager.App.ViewModels;

public sealed class TemplateListItemViewModel
{
    public TemplateListItemViewModel(TemplateDto template)
    {
        Template = template;
        Id = template.Id;
        Kind = template.Kind;
        Name = template.Name;
        Content = template.Content;
        KindLabel = template.Kind == TemplateKind.Text ? "简介文本" : "翻译提示词";
        Preview = CreatePreview(template.Content);
        UpdatedText = $"更新于 {template.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
    }

    public TemplateDto Template { get; }
    public Guid Id { get; }
    public TemplateKind Kind { get; }
    public string Name { get; }
    public string Content { get; }
    public string KindLabel { get; }
    public string Preview { get; }
    public string UpdatedText { get; }

    private static string CreatePreview(string content)
    {
        var singleLine = string.Join(' ', content.Split(
            ['\r', '\n', '\t'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return singleLine.Length <= 180 ? singleLine : singleLine[..180] + "…";
    }
}

public sealed partial class TemplateEditorViewModel : ObservableObject
{
    private readonly ITemplateService _templateService;
    private readonly Guid? _editingTemplateId;
    private readonly TemplateKind _kind;

    public TemplateEditorViewModel(
        ITemplateService templateService,
        TemplateKind kind,
        TemplateDto? existing = null)
    {
        _templateService = templateService;
        _kind = existing?.Kind ?? kind;
        _editingTemplateId = existing?.Id;
        Name = existing?.Name ?? string.Empty;
        Content = existing?.Content ?? string.Empty;
        KindLabel = _kind == TemplateKind.Text
            ? "简介文本模板：套用到播放列表的“视频简介模板”，支持 {title}、{url}、{date}、{custom}。"
            : "翻译提示词模板：套用到播放列表的“LLM 翻译提示词”，供后续字幕翻译使用。";
    }

    public bool IsEditMode => _editingTemplateId.HasValue;
    public string DialogTitle => IsEditMode
        ? "编辑模板"
        : _kind == TemplateKind.Text ? "新建简介文本模板" : "新建翻译提示词模板";
    public string PrimaryButtonText => IsEditMode ? "保存" : "创建";
    public string KindLabel { get; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Content { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NameError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ContentError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GeneralError { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasContentError => !string.IsNullOrEmpty(ContentError);
    public bool HasGeneralError => !string.IsNullOrEmpty(GeneralError);
    public TemplateDto? SavedTemplate { get; private set; }

    partial void OnNameChanged(string value)
    {
        NameError = string.Empty;
        ClearGeneralError();
    }

    partial void OnContentChanged(string value)
    {
        ContentError = string.Empty;
        ClearGeneralError();
    }

    partial void OnNameErrorChanged(string value) => OnPropertyChanged(nameof(HasNameError));
    partial void OnContentErrorChanged(string value) => OnPropertyChanged(nameof(HasContentError));
    partial void OnGeneralErrorChanged(string value) => OnPropertyChanged(nameof(HasGeneralError));

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        ClearErrors();
        IsSaving = true;
        try
        {
            var result = _editingTemplateId.HasValue
                ? await _templateService.UpdateTemplateAsync(
                    _editingTemplateId.Value,
                    new TemplateUpdateInput(Name, Content),
                    cancellationToken)
                : await _templateService.CreateTemplateAsync(
                    new TemplateInput(_kind, Name, Content),
                    cancellationToken);
            if (result.IsSuccess && result.Value is not null)
            {
                SavedTemplate = result.Value;
                return true;
            }

            if (result.FieldErrors.TryGetValue(TemplateService.NameField, out var nameError))
            {
                NameError = nameError;
            }

            if (result.FieldErrors.TryGetValue(TemplateService.ContentField, out var contentError))
            {
                ContentError = contentError;
            }

            if (!HasNameError && !HasContentError)
            {
                GeneralError = result.ErrorMessage ?? "保存模板失败。";
            }

            return false;
        }
        catch (Exception exception)
        {
            GeneralError = $"保存模板失败：{exception.Message}";
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ClearErrors()
    {
        NameError = string.Empty;
        ContentError = string.Empty;
        GeneralError = string.Empty;
    }

    private void ClearGeneralError()
    {
        if (!string.IsNullOrEmpty(GeneralError))
        {
            GeneralError = string.Empty;
        }
    }
}
