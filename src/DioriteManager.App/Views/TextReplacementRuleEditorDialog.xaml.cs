using DioriteManager.App.Services;
using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class TextReplacementRuleEditorDialog : ContentDialog
{
    public TextReplacementRuleEditorViewModel ViewModel { get; }

    public TextReplacementRuleEditorDialog(TextReplacementRuleEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        FocusDismissalBehavior.Attach(DialogRoot, FocusSink);
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (!await ViewModel.SaveAsync())
            {
                args.Cancel = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
