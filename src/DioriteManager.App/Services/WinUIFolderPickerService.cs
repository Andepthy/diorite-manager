using DioriteManager.Application.Abstractions;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DioriteManager.App.Services;

/// <summary>
/// WinRT implementation of <see cref="IFolderPickerService"/> using the main window handle.
/// </summary>
public sealed class WinUIFolderPickerService : IFolderPickerService
{
    public async Task<string?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary
        };
        picker.FileTypeFilter.Add("*");

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
