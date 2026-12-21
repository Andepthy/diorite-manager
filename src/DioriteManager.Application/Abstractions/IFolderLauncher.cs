namespace DioriteManager.Application.Abstractions;

/// <summary>
/// Opens a local directory in the system file explorer.
/// </summary>
public interface IFolderLauncher
{
    Task<(bool Success, string? ErrorMessage)> OpenFolderAsync(string path, CancellationToken cancellationToken = default);
}
