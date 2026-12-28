using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace DioriteManager.App;

/// <summary>
/// Custom entry point. It checks the Windows App SDK single-instance registration
/// before creating any window, services or database work. A second launch is redirected
/// to the existing instance and then exits without constructing the WinUI application.
/// </summary>
public static class Program
{
    private const string SingleInstanceKey = "DioriteManager.App.MainInstance";
    private const uint Infinite = 0xFFFFFFFF;

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (DecideRedirection())
        {
            return 0;
        }

        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        App.ShutdownNotifications();
        return 0;
    }

    private static bool DecideRedirection()
    {
        var activationArguments = AppInstance.GetCurrent().GetActivatedEventArgs();
        var mainInstance = AppInstance.FindOrRegisterForKey(SingleInstanceKey);
        if (mainInstance.IsCurrent)
        {
            mainInstance.Activated += OnActivated;
            return false;
        }

        RedirectActivationTo(activationArguments, mainInstance);
        return true;
    }

    private static void OnActivated(object? sender, AppActivationArguments args)
    {
        App.ActivateMainWindowFromExternalInstance();
    }

    private static void RedirectActivationTo(AppActivationArguments args, AppInstance mainInstance)
    {
        var redirectEvent = CreateEvent(IntPtr.Zero, manualReset: true, initialState: false, name: null);
        if (redirectEvent == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建单实例重定向事件。");
        }

        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await mainInstance.RedirectActivationToAsync(args);
                }
                finally
                {
                    SetEvent(redirectEvent);
                }
            });

            _ = CoWaitForMultipleObjects(
                flags: 0,
                milliseconds: Infinite,
                handles: 1,
                handleArray: [redirectEvent],
                index: out _);

            try
            {
                using var process = Process.GetProcessById((int)mainInstance.ProcessId);
                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    SetForegroundWindow(process.MainWindowHandle);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                // The main process may still be starting or may not expose a window yet.
                // Its activation handler will bring the window forward when it is ready.
                Debug.WriteLine($"Unable to focus the existing instance: {exception.Message}");
            }
        }
        finally
        {
            CloseHandle(redirectEvent);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEvent(
        IntPtr eventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool manualReset,
        [MarshalAs(UnmanagedType.Bool)] bool initialState,
        string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr eventHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern uint CoWaitForMultipleObjects(
        uint flags,
        uint milliseconds,
        ulong handles,
        IntPtr[] handleArray,
        out uint index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);
}
