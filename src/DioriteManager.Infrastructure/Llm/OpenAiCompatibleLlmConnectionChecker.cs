using System.Net.Http.Headers;
using System.Text.Json;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Translation;

namespace DioriteManager.Infrastructure.Llm;

/// <summary>
/// Calls the OpenAI-compatible /models endpoint to verify connectivity and retrieve a
/// transient model list. The list is returned to the dialog and never persisted.
/// </summary>
public sealed class OpenAiCompatibleLlmConnectionChecker(HttpClient httpClient) : ILlmConnectionChecker
{
    public async Task<LlmConnectionCheckResult> CheckAsync(
        string apiBase,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (LlmProfileValidation.ValidateApiBase(apiBase) is { } apiBaseError)
        {
            return LlmConnectionCheckResult.Failure(apiBaseError);
        }

        var normalizedApiKey = apiKey?.Trim() ?? string.Empty;
        if (LlmProfileValidation.ValidateApiKey(normalizedApiKey, required: true) is { } apiKeyError)
        {
            return LlmConnectionCheckResult.Failure(apiKeyError);
        }

        Uri modelsUri;
        try
        {
            modelsUri = BuildModelsUri(apiBase);
        }
        catch (UriFormatException exception)
        {
            return LlmConnectionCheckResult.Failure($"API 地址无效：{exception.Message}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, modelsUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", normalizedApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var detail = SummarizeError(body, normalizedApiKey);
                return LlmConnectionCheckResult.Failure(
                    $"LLM 服务返回 HTTP {(int)response.StatusCode}" +
                    (string.IsNullOrWhiteSpace(response.ReasonPhrase) ? string.Empty : $" {response.ReasonPhrase}") +
                    (detail.Length == 0 ? "。" : $"：{detail}"));
            }

            if (TryParseModels(body, out var models))
            {
                return LlmConnectionCheckResult.Success(models);
            }

            return LlmConnectionCheckResult.Failure("LLM 服务返回的模型列表格式无法识别。");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return LlmConnectionCheckResult.Failure("检查 LLM 连接超时，请检查 API 地址和网络。");
        }
        catch (HttpRequestException exception)
        {
            return LlmConnectionCheckResult.Failure($"无法连接 LLM 服务：{exception.Message}");
        }
    }

    public static Uri BuildModelsUri(string apiBase)
    {
        var uri = new Uri(apiBase.Trim(), UriKind.Absolute);
        var builder = new UriBuilder(uri);
        var path = builder.Path.TrimEnd('/');
        if (string.IsNullOrEmpty(path))
        {
            path = "/v1";
        }

        builder.Path = path + "/models";
        return builder.Uri;
    }

    private static bool TryParseModels(string body, out IReadOnlyList<string> models)
    {
        models = [];
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            JsonElement array;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("data", out array) &&
                array.ValueKind == JsonValueKind.Array)
            {
                // Standard OpenAI-compatible response.
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                array = root;
            }
            else
            {
                return false;
            }

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in array.EnumerateArray())
            {
                string? id = item.ValueKind switch
                {
                    JsonValueKind.String => item.GetString(),
                    JsonValueKind.Object when item.TryGetProperty("id", out var idElement) &&
                                               idElement.ValueKind == JsonValueKind.String
                        => idElement.GetString(),
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(id))
                {
                    found.Add(id.Trim());
                }
            }

            models = found.OrderBy(model => model, StringComparer.OrdinalIgnoreCase).ToList();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string SummarizeError(string body, string apiKey)
    {
        var summary = body.Trim();
        if (summary.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(summary);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String)
            {
                summary = message.GetString() ?? summary;
            }
        }
        catch (JsonException)
        {
            // Keep the original body and trim it below.
        }

        summary = SensitiveTextRedactor.Redact(summary, apiKey);
        summary = string.Join(
            " ",
            summary.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return summary.Length <= 300 ? summary : summary[..300] + "…";
    }
}
