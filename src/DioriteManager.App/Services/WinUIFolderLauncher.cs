using DioriteManager.Application.Abstractions;
using Windows.System;

namespace DioriteManager.App.Services;

/// <summary>
/// Opens local directories using WinRT <see cref="Launcher"/> instead of spawning shell processes directly.
/// </summary>
public sealed class WinUIFolderLauncher : IFolderLauncher
{
    public async Task<(bool Success, string? ErrorMessage)> OpenFolderAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (false, "未配置文件夹路径。");
        }

        if (!Directory.Exists(path))
        {
            return (false, $"文件夹不存在：{path}");
        }

        try
        {
            var launched = await Launcher.LaunchFolderPathAsync(path);
            return launched
                ? (true, null)
                : (false, $"无法打开文件夹：{path}");
        }
        catch (Exception ex)
        {
            return (false, $"打开文件夹失败：{ex.Message}");
        }
    }
}
