using DioriteManager.Application.Abstractions;
using Windows.System;

namespace DioriteManager.App.Services;

/// <summary>
/// Opens links in the system default browser through WinRT <see cref="Launcher"/>.
/// </summary>
public sealed class WinUIExternalUriLauncher : IExternalUriLauncher
{
    public async Task<(bool Success, string? ErrorMessage)> OpenAsync(
        string uri,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var target) ||
            target.Scheme is not ("http" or "https"))
        {
            return (false, "无法打开链接：地址无效。");
        }

        try
        {
            var launched = await Launcher.LaunchUriAsync(target);
            return launched
                ? (true, null)
                : (false, "无法打开系统默认浏览器。");
        }
        catch (Exception exception)
        {
            return (false, $"无法打开链接：{exception.Message}");
        }
    }
}
