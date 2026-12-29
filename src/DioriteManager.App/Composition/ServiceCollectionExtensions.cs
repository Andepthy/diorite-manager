using DioriteManager.App.Services;
using DioriteManager.App.ViewModels;
using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Playlists;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Synchronization;
using DioriteManager.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.App.Composition;

/// <summary>
/// Composition root wiring together Core, Application, Infrastructure, and App services.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();

        services.AddDioriteInfrastructure();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPlaylistService, PlaylistService>();
        services.AddSingleton<IPlaylistSyncService, PlaylistSyncService>();
        services.AddSingleton<IVideoMetadataService, VideoMetadataService>();
        services.AddSingleton<IVideoAssetOpenService, VideoAssetOpenService>();
        services.AddSingleton<IDownloadFormatService, DownloadFormatService>();
        services.AddSingleton<IJobCompletionNotifier, WinUIJobCompletionNotifier>();
        services.AddSingleton<IDownloadJobService, DownloadJobService>();
        services.AddSingleton<IFolderPickerService, WinUIFolderPickerService>();
        services.AddSingleton<IFolderLauncher, WinUIFolderLauncher>();
        services.AddSingleton<IFileLauncher, WinUIFileLauncher>();
        services.AddSingleton<IExternalUriLauncher, WinUIExternalUriLauncher>();
        services.AddSingleton<IFilePickerService, WinUIFilePickerService>();
        services.AddSingleton<IThemeApplier, WinUIThemeApplier>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<TextToolsViewModel>();
        services.AddSingleton<MainPageViewModel>();

        return services.BuildServiceProvider();
    }
}
