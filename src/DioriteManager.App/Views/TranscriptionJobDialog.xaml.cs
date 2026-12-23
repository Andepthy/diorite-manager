using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class TranscriptionJobDialog : ContentDialog
{
    public TranscriptionJobEditorViewModel ViewModel { get; }

    public TranscriptionJobDialog(TranscriptionJobEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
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
