using DioriteManager.Application.Abstractions;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DioriteManager.App.Services;

public sealed class WinUIFilePickerService : IFilePickerService
{
    public async Task<string?> PickExecutableAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            ViewMode = PickerViewMode.List
        };
        picker.FileTypeFilter.Add(".exe");

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
