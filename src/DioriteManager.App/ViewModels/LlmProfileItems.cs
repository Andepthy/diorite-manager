namespace DioriteManager.App.ViewModels;

public sealed record LlmProfileListItemViewModel(
    Guid Id,
    string Name,
    string ApiBase,
    string Model,
    bool HasApiKey)
{
    public string Summary => string.IsNullOrWhiteSpace(Model) ? "未设置模型" : Model;
    public string EditAutomationName => $"编辑 LLM 配置：{Name}";
    public string DeleteAutomationName => $"删除 LLM 配置：{Name}";
}

/// <summary>Selection shown in the task dialog; only profiles with a saved key are included.</summary>
public sealed record LlmTranslationProfileOption(
    Guid Id,
    string Name,
    string Model)
{
    public string DisplayName =>
        $"{Name} · {(string.IsNullOrWhiteSpace(Model) ? "未设置模型" : Model)}";
}

public sealed record LlmProfileEditRequest(
    Guid? Id,
    string Name,
    string ApiBase,
    string Model,
    string? ApiKey);

public sealed record LlmProfileSaveResult(
    bool IsSuccess,
    LlmProfileListItemViewModel? Profile,
    IReadOnlyDictionary<string, string> FieldErrors,
    string? GeneralError)
{
    public static LlmProfileSaveResult Success(LlmProfileListItemViewModel? profile) =>
        new(true, profile, new Dictionary<string, string>(), null);

    public static LlmProfileSaveResult Failure(
        IReadOnlyDictionary<string, string>? fieldErrors = null,
        string? generalError = null) =>
        new(false, null, fieldErrors ?? new Dictionary<string, string>(), generalError);
}
