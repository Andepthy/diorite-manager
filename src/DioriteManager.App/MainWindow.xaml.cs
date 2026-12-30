using System.Runtime.InteropServices;
using DioriteManager.App.Services;
using DioriteManager.App.Views;
using DioriteManager.Application.Settings;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DioriteManager.App;

/// <summary>
/// Main application window hosting the root navigation frame.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Enable Mica on supported systems (Windows 11+); on Windows 10 fall back to
        // the solid theme surface layer so transparent page content stays readable.
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
            BackdropFallback.Visibility = Visibility.Collapsed;
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ApplyTitleBarCaptionButtons();
        }
        RootLayout.ActualThemeChanged += (_, _) => ApplyTitleBarCaptionButtons();

        ConfigureMinimumWindowSize();
        FocusDismissalBehavior.Attach(RootLayout, FocusSink);

        RootFrame.Navigate(typeof(MainPage));
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        var elementTheme = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        RootLayout.RequestedTheme = elementTheme;
        ApplyTitleBarCaptionButtons();
    }

    private void ApplyTitleBarCaptionButtons()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        // Caption buttons have their own theme state and do not inherit RootLayout.RequestedTheme.
        // Follow the resolved theme; using ActualTheme also covers live Windows theme changes.
        var isDark = RootLayout.ActualTheme == ElementTheme.Dark;
        var foreground = isDark
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(255, 0, 0, 0);
        var hoverBackground = isDark
            ? Color.FromArgb(24, 255, 255, 255)
            : Color.FromArgb(24, 0, 0, 0);
        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredTheme = isDark ? TitleBarTheme.Dark : TitleBarTheme.Light;

        // WinUI Gallery explicitly supplies these three caption colors: AppWindow's
        // theme defaults can show the wrong hover surface for minimize/maximize
        // while the app is running. The palette matches Gallery's TitleBarHelper.
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hoverBackground;
    }

    private void OnTitleBarPaneToggleRequested(TitleBar sender, object args)
    {
        if (RootFrame.Content is MainPage mainPage)
        {
            mainPage.ToggleNavigationPane();
        }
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
