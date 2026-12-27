namespace DioriteManager.Application.Settings;

public sealed record LlmConnectionCheckResult(
    bool IsSuccess,
    IReadOnlyList<string> Models,
    string? ErrorMessage)
{
    public static LlmConnectionCheckResult Success(IReadOnlyList<string> models) =>
        new(true, models, null);

    public static LlmConnectionCheckResult Failure(string errorMessage) =>
        new(false, [], errorMessage);
}

/// <summary>
/// Verifies an OpenAI-compatible endpoint and retrieves its model list for the current
/// dialog session only. Implementations must not persist the retrieved list.
/// </summary>
public interface ILlmConnectionChecker
{
    Task<LlmConnectionCheckResult> CheckAsync(
        string apiBase,
        string apiKey,
        CancellationToken cancellationToken = default);
}
