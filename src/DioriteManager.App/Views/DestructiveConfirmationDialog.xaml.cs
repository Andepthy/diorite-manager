using Microsoft.UI.Xaml.Controls;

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
}
