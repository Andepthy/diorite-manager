using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace DioriteManager.App.Converters;

/// <summary>
/// Converts an error flag to the corresponding <see cref="InfoBarSeverity"/>.
/// </summary>
public sealed class BoolToInfoBarSeverityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        return value is true ? InfoBarSeverity.Error : InfoBarSeverity.Success;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
