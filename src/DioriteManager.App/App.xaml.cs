using DioriteManager.App.Composition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace DioriteManager.App;

/// <summary>
/// Application entry point owning the root dependency injection container and main window.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    public static Window Window { get; private set; } = null!;

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    public static ServiceProvider Services { get; private set; } = null!;

    public static nint WindowHandle =>
        WinRT.Interop.WindowNative.GetWindowHandle(Window);

    public App()
    {
        InitializeComponent();
        Services = ServiceCollectionExtensions.BuildServiceProvider();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Window = new MainWindow();
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Window.Activate();
    }
}
