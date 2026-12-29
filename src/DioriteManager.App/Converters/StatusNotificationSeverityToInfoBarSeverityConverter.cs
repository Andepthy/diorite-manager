using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace DioriteManager.App.Converters;

/// <summary>
/// Maps a <see cref="StatusNotificationSeverity"/> to the corresponding <see cref="InfoBarSeverity"/>.
/// </summary>
public sealed partial class StatusNotificationSeverityToInfoBarSeverityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value switch
        {
            StatusNotificationSeverity.Error => InfoBarSeverity.Error,
            StatusNotificationSeverity.Informational => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Success
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
