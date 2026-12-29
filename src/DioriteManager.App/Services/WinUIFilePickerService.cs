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

    public async Task<string?> PickBackupFileForOpenAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List
        };
        picker.FileTypeFilter.Add(".dioritebackup");

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickBackupFileForSaveAsync(string suggestedFileName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName
        };
        picker.FileTypeChoices.Add("Diorite Manager 备份", [".dioritebackup"]);

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickTextFileForOpenAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List
        };
        foreach (var extension in new[] { ".srt", ".vtt", ".ass", ".ssa", ".lrc", ".txt" })
        {
            picker.FileTypeFilter.Add(extension);
        }

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickTextFileForSaveAsync(string suggestedFileName, string extension)
    {
        if (string.IsNullOrWhiteSpace(extension) || extension[0] != '.')
        {
            extension = ".txt";
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName
        };
        var label = extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? "文本文件"
            : $"{extension.TrimStart('.').ToUpperInvariant()} 字幕";
        picker.FileTypeChoices.Add(label, [extension]);

        InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }
}
