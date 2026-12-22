using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class CreateDownloadJobDialog : ContentDialog
{
    public DownloadJobEditorViewModel ViewModel { get; }

    public CreateDownloadJobDialog(DownloadJobEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    private async void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        await ViewModel.LoadFormatsAsync();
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
