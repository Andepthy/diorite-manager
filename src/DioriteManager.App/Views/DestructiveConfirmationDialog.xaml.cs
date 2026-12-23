using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DioriteManager.App.Views;

/// <summary>
/// Native ContentDialog confirmation used for every delete / remove action. The primary
/// action uses the critical theme color while cancel remains the default button.
/// </summary>
public sealed partial class DestructiveConfirmationDialog : ContentDialog
{
    public DestructiveConfirmationDialog(
        string title,
        string warningText,
        string message,
        string confirmButtonText)
    {
        DialogTitle = title;
        WarningText = warningText;
        Message = message;
        ConfirmButtonText = confirmButtonText;
        InitializeComponent();
    }

    public string DialogTitle { get; }

    public string WarningText { get; }

    public string Message { get; }

    public string ConfirmButtonText { get; }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        // DefaultButton=None keeps WinUI from applying AccentButtonStyle to "取消".
        // ContentDialog assigns its own initial focus after Opened, so defer until the
        // popup has settled and give the neutral close button the safe default focus.
        DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () => _ = FocusCloseButton());
    }

    private bool FocusCloseButton()
    {
        if (XamlRoot is not { } xamlRoot)
        {
            return false;
        }

        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not { } popupContent ||
                FindCloseButton(popupContent) is not { } closeButton)
            {
                continue;
            }

            // Built-in ContentDialog buttons default to IsTabStop=False; opt the neutral
            // close button into programmatic focus explicitly.
            closeButton.IsTabStop = true;
            if (closeButton.Focus(FocusState.Programmatic))
            {
                return true;
            }
        }

        return false;
    }

    private static Button? FindCloseButton(DependencyObject parent)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button button &&
                (button.Name == "CloseButton" ||
                 AutomationProperties.GetAutomationId(button) == "CloseButton") &&
                button.Visibility == Visibility.Visible &&
                button.IsEnabled)
            {
                return button;
            }

            if (FindCloseButton(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
