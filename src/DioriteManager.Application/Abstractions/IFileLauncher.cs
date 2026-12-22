namespace DioriteManager.Application.Abstractions;

/// <summary>
/// Opens a local file with its Windows file association.
/// </summary>
public interface IFileLauncher
{
    Task<(bool Success, string? ErrorMessage)> OpenFileAsync(
        string path,
        CancellationToken cancellationToken = default);
}
