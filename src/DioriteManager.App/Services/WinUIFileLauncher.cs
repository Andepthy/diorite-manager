using DioriteManager.Application.Abstractions;
using DioriteManager.Infrastructure.FileSystem;
using Windows.Storage;
using Windows.System;

namespace DioriteManager.App.Services;

/// <summary>
/// Opens local files with their Windows file association through WinRT <see cref="Launcher"/>.
/// </summary>
public sealed class WinUIFileLauncher : IFileLauncher
{
    public async Task<(bool Success, string? ErrorMessage)> OpenFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (false, "未指定要打开的文件。");
        }

        if (!File.Exists(path))
        {
            return (false, $"文件不存在：{path}");
        }

        try
        {
            var physicalPath = FinalPathResolver.Resolve(path);
            var file = await StorageFile.GetFileFromPathAsync(physicalPath);
            var launched = await Launcher.LaunchFileAsync(file);
            return launched
                ? (true, null)
                : (false, $"无法找到可打开此文件的关联程序：{Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            return (false, $"打开文件失败：{ex.Message}");
        }
    }
}
