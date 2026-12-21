using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

/// <summary>
/// Shared dialog for creating and editing playlists.
/// </summary>
public sealed partial class CreateEditPlaylistDialog : ContentDialog
{
    public PlaylistEditorViewModel ViewModel { get; }

    public CreateEditPlaylistDialog(PlaylistEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var saved = await ViewModel.SaveAsync();
            if (!saved)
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
