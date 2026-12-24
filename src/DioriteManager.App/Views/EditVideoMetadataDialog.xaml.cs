using DioriteManager.App.ViewModels;
using DioriteManager.App.Services;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class EditVideoMetadataDialog : ContentDialog
{
    public EditVideoMetadataViewModel ViewModel { get; }

    public EditVideoMetadataDialog(EditVideoMetadataViewModel viewModel)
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
