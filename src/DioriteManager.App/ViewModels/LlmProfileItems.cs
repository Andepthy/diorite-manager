namespace DioriteManager.App.ViewModels;

public sealed record LlmProfileListItemViewModel(
    Guid Id,
    string Name,
    string ApiBase,
    string Model,
    int BatchSize,
    int ThreadCount,
    bool HasApiKey)
{
    public string Summary =>
        $"{(string.IsNullOrWhiteSpace(Model) ? "未设置模型" : Model)} · 批处理 {BatchSize} · 线程 {ThreadCount} · " +
        $"API Key {(HasApiKey ? "已保存" : "未保存")}";
}

/// <summary>Selection shown in the task dialog; only profiles with a saved key are included.</summary>
public sealed record LlmTranslationProfileOption(
    Guid Id,
    string Name,
    string Model,
    int BatchSize,
    int ThreadCount)
{
    public string DisplayName =>
        $"{Name} · {(string.IsNullOrWhiteSpace(Model) ? "未设置模型" : Model)}";
}

public sealed record LlmProfileEditRequest(
    Guid? Id,
    string Name,
    string ApiBase,
    string Model,
    string? ApiKey,
    int BatchSize,
    int ThreadCount);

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
