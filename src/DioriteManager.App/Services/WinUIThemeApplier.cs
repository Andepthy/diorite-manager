using DioriteManager.Application.Settings;

namespace DioriteManager.App.Services;

public sealed class WinUIThemeApplier : IThemeApplier
{
    public void Apply(AppThemePreference preference)
    {
        if (App.Window is MainWindow mainWindow)
        {
            mainWindow.ApplyTheme(preference);
        }
    }
}
