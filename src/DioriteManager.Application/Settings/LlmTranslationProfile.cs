namespace DioriteManager.Application.Settings;

/// <summary>
/// Non-secret settings for one VideoCaptioner LLM configuration. The API key is stored
/// separately in Windows Credential Manager and is never serialized with these fields.
/// </summary>
public sealed record LlmTranslationProfile
{
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string ApiBase { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public int BatchSize { get; init; } = LlmProfileValidation.DefaultBatchSize;

    public int ThreadCount { get; init; } = LlmProfileValidation.DefaultThreadCount;
}

public static class LlmProfileValidation
{
    public const string NameField = "Name";
    public const string ApiBaseField = "ApiBase";
    public const string ModelField = "Model";
    public const string BatchSizeField = "BatchSize";
    public const string ThreadCountField = "ThreadCount";
    public const string ApiKeyField = "ApiKey";

    public const int MaxNameLength = 100;
    public const int MaxApiBaseLength = 2048;
    public const int MaxModelLength = 256;
    public const int MaxApiKeyLength = 1024;
    public const int MinBatchSize = 5;
    public const int MaxBatchSize = 50;
    public const int MinThreadCount = 1;
    public const int MaxThreadCount = 50;
    public const int DefaultBatchSize = 20;
    public const int DefaultThreadCount = 4;

    public static LlmTranslationProfile Normalize(LlmTranslationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile with
        {
            Name = profile.Name.Trim(),
            ApiBase = profile.ApiBase.Trim(),
            Model = profile.Model.Trim()
        };
    }

    public static IReadOnlyDictionary<string, string> Validate(LlmTranslationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            errors[NameField] = "请填写配置名称。";
        }
        else if (profile.Name.Trim().Length > MaxNameLength)
        {
            errors[NameField] = $"配置名称不能超过 {MaxNameLength} 个字符。";
        }

        if (ValidateApiBase(profile.ApiBase) is { } apiBaseError)
        {
            errors[ApiBaseField] = apiBaseError;
        }

        if (string.IsNullOrWhiteSpace(profile.Model))
        {
            errors[ModelField] = "请填写模型名称。";
        }
        else if (profile.Model.Trim().Length > MaxModelLength)
        {
            errors[ModelField] = $"模型名称不能超过 {MaxModelLength} 个字符。";
        }

        if (profile.BatchSize is < MinBatchSize or > MaxBatchSize)
        {
            errors[BatchSizeField] = $"批处理大小必须在 {MinBatchSize} 到 {MaxBatchSize} 之间。";
        }

        if (profile.ThreadCount is < MinThreadCount or > MaxThreadCount)
        {
            errors[ThreadCountField] = $"线程数必须在 {MinThreadCount} 到 {MaxThreadCount} 之间。";
        }

        return errors;
    }

    public static string? ValidateApiBase(string? apiBase)
    {
        var value = apiBase?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            return "请填写 API 地址。";
        }

        if (value.Length > MaxApiBaseLength)
        {
            return $"API 地址不能超过 {MaxApiBaseLength} 个字符。";
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return "API 地址必须是有效的 http 或 https 地址。";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return "API 地址不能包含用户名、密码、查询参数或片段；API Key 请单独保存。";
        }

        return null;
    }

    public static string? ValidateApiKey(string? apiKey, bool required)
    {
        var value = apiKey?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            return required ? "请填写 API Key。" : null;
        }

        return value.Length > MaxApiKeyLength
            ? $"API Key 不能超过 {MaxApiKeyLength} 个字符。"
            : null;
    }
}

/// <summary>
/// Secure, per-profile API key storage. Implementations must not expose keys through
/// logs, settings files, backups, or task records.
/// </summary>
public interface ILlmCredentialStore
{
    Task<string?> GetApiKeyAsync(Guid profileId, CancellationToken cancellationToken = default);

    Task SaveApiKeyAsync(Guid profileId, string apiKey, CancellationToken cancellationToken = default);

    Task DeleteApiKeyAsync(Guid profileId, CancellationToken cancellationToken = default);
}
