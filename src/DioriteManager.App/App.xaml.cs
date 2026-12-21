using DioriteManager.App.Composition;
using DioriteManager.Infrastructure.Persistence;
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
        UnhandledException += OnUnhandledException;
        Services = ServiceCollectionExtensions.BuildServiceProvider();
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        TryAppendErrorLog("app-error.log", $"[{DateTimeOffset.Now:O}] {e.Message}{Environment.NewLine}{e.Exception}{Environment.NewLine}");
    }

    private static void TryAppendErrorLog(string fileName, string entry)
    {
        try
        {
            var logDir = Path.Combine(
                DatabaseOptions.GetDefaultAppDataDirectory(),
                "logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, fileName), entry);
        }
        catch (Exception loggingException)
        {
            // Logging must never hide the original error or trigger a second failure.
            System.Diagnostics.Debug.WriteLine($"Unable to write application error log: {loggingException}");
        }
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            Window = new MainWindow();
            DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            Window.Activate();
        }
        catch (Exception ex)
        {
            TryAppendErrorLog("startup-error.log", $"[{DateTimeOffset.Now:O}] Window startup failed.{Environment.NewLine}{ex}{Environment.NewLine}");
            throw;
        }
    }
}
