using DioriteManager.App.Composition;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using System.Runtime.InteropServices;

namespace DioriteManager.App;

/// <summary>
/// Application entry point owning the root dependency injection container and main window.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    public static Window? Window { get; private set; }

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    public static ServiceProvider Services { get; private set; } = null!;

    public static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(
        Window ?? throw new InvalidOperationException("主窗口尚未创建。"));

    private static bool _activationPending;
    private static bool _notificationsRegistered;

    private const int SwRestore = 9;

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

    public static void ActivateMainWindowFromExternalInstance()
    {
        var dispatcher = DispatcherQueue;
        if (Window is null || dispatcher is null || !dispatcher.TryEnqueue(BringMainWindowToForeground))
        {
            _activationPending = true;
            return;
        }
    }

    private static void BringMainWindowToForeground()
    {
        _activationPending = false;
        if (Window is null)
        {
            return;
        }

        var windowHandle = WindowHandle;
        if (IsIconic(windowHandle))
        {
            ShowWindow(windowHandle, SwRestore);
        }

        Window.Activate();
        SetForegroundWindow(windowHandle);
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
            if (_activationPending)
            {
                BringMainWindowToForeground();
            }

            InitializeNotifications();
        }
        catch (Exception ex)
        {
            TryAppendErrorLog("startup-error.log", $"[{DateTimeOffset.Now:O}] Window startup failed.{Environment.NewLine}{ex}{Environment.NewLine}");
            throw;
        }
    }

    /// <summary>Unregisters app notifications when the message loop ends.</summary>
    public static void ShutdownNotifications()
    {
        if (!_notificationsRegistered)
        {
            return;
        }

        _notificationsRegistered = false;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to unregister app notifications: {exception}");
        }
    }

    private static void InitializeNotifications()
    {
        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                return;
            }

            var manager = AppNotificationManager.Default;
            // Attach before Register so notification invocations stay in this process.
            manager.NotificationInvoked += OnNotificationInvoked;
            manager.Register();
            _notificationsRegistered = true;
        }
        catch (Exception exception)
        {
            TryAppendErrorLog(
                "app-error.log",
                $"[{DateTimeOffset.Now:O}] Registering app notifications failed.{Environment.NewLine}{exception}{Environment.NewLine}");
        }
    }

    private static void OnNotificationInvoked(
        AppNotificationManager sender,
        AppNotificationActivatedEventArgs args)
    {
        // Clicking a task completion notification brings the single-instance window forward.
        ActivateMainWindowFromExternalInstance();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr windowHandle, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);
}
