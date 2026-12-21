using System.Runtime.InteropServices;
using DioriteManager.App.Views;
using DioriteManager.Application.Settings;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace DioriteManager.App;

/// <summary>
/// Main application window hosting the root navigation frame.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Enable Mica on supported systems (Windows 11+); gracefully fall back on Windows 10.
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        ConfigureMinimumWindowSize();

        RootFrame.Navigate(typeof(MainPage));
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        RootLayout.RequestedTheme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void ConfigureMinimumWindowSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (dpi == 0)
        {
            return;
        }

        // PreferredMinimumWidth/Height use physical pixels. Keep a layout-safe minimum
        // of 960 x 640 effective pixels across display scaling factors.
        var scale = dpi / 96d;
        presenter.PreferredMinimumWidth = (int)Math.Round(960 * scale);
        presenter.PreferredMinimumHeight = (int)Math.Round(640 * scale);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
