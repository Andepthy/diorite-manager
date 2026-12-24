using DioriteManager.App.ViewModels;
using DioriteManager.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

/// <summary>
/// Shared dialog for creating and editing playlists.
/// </summary>
public sealed partial class CreateEditPlaylistDialog : ContentDialog
{
    private FrameworkElement? _windowContent;

    public PlaylistEditorViewModel ViewModel { get; }

    public CreateEditPlaylistDialog(PlaylistEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        FocusDismissalBehavior.Attach(FormScrollViewer, this);
    }

    private void OnWindowContentSizeChanged(object sender, SizeChangedEventArgs args) => UpdateViewportHeight();

    private void UpdateViewportHeight()
    {
        var availableHeight = XamlRoot?.Size.Height ?? 0;
        if (availableHeight > 0)
        {
            FormScrollViewer.MaxHeight = Math.Clamp(availableHeight - 170, 180, 560);
        }
    }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        UpdateViewportHeight();
        if (XamlRoot?.Content is FrameworkElement windowContent)
        {
            _windowContent = windowContent;
            _windowContent.SizeChanged += OnWindowContentSizeChanged;
        }
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        if (_windowContent is not null)
        {
            _windowContent.SizeChanged -= OnWindowContentSizeChanged;
            _windowContent = null;
        }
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
