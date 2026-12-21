namespace DioriteManager.Application.Abstractions;

/// <summary>
/// Opens a native folder picker dialog without coupling ViewModels to WinRT types.
/// </summary>
public interface IFolderPickerService
{
    Task<string?> PickFolderAsync(CancellationToken cancellationToken = default);
}
