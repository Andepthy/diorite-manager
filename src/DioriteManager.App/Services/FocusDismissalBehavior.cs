using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace DioriteManager.App.Services;

/// <summary>
/// Clears a focused text input when pointer input lands on a non-focusable surface of the
/// page. Native controls keep their own focus behavior when the pointer targets them.
/// </summary>
internal static class FocusDismissalBehavior
{
    public static void Attach(UIElement root, Control fallbackFocusTarget)
    {
        root.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler((_, args) =>
            {
                if (root.XamlRoot is not { } xamlRoot ||
                    FocusManager.GetFocusedElement(xamlRoot) is not
                        (TextBox or PasswordBox or RichEditBox or AutoSuggestBox) ||
                    args.OriginalSource is not DependencyObject source ||
                    IsInsideFocusableControl(source, root))
                {
                    return;
                }

                if (!fallbackFocusTarget.Focus(FocusState.Pointer))
                {
                    // A plain container is not programmatically focusable in WinUI. The
                    // dedicated sink Button is used instead of TryMoveFocus, which would
                    // jump to the first editable field in the page.
                    fallbackFocusTarget.IsTabStop = true;
                    fallbackFocusTarget.Focus(FocusState.Pointer);
                }
            }),
            handledEventsToo: true);
    }

    private static bool IsInsideFocusableControl(DependencyObject source, DependencyObject root)
    {
        for (var current = source;
             current is not null && !ReferenceEquals(current, root);
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Control { IsTabStop: true, IsEnabled: true })
            {
                return true;
            }
        }

        return false;
    }
}
