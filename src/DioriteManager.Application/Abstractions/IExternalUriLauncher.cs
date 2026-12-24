namespace DioriteManager.Application.Abstractions;

/// <summary>
/// Opens an absolute external URI with the user's default browser or protocol handler.
/// </summary>
public interface IExternalUriLauncher
{
    Task<(bool Success, string? ErrorMessage)> OpenAsync(
        string uri,
        CancellationToken cancellationToken = default);
}
