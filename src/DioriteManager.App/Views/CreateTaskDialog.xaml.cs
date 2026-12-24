using DioriteManager.App.ViewModels;
using DioriteManager.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class CreateTaskDialog : ContentDialog
{
    private FrameworkElement? _windowContent;

    public TaskEditorViewModel ViewModel { get; }

    public CreateTaskDialog(TaskEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        FocusDismissalBehavior.Attach(DialogRoot, FocusSink);
    }

    private void OnWindowContentSizeChanged(object sender, SizeChangedEventArgs args) => UpdateViewportHeight();

    private void UpdateViewportHeight()
    {
        var availableHeight = XamlRoot?.Size.Height ?? 0;
        if (availableHeight > 0)
        {
            DialogRoot.Height = Math.Clamp(availableHeight - 170, 240, 560);
        }
    }

    private async void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        UpdateViewportHeight();
        if (XamlRoot?.Content is FrameworkElement windowContent)
        {
            _windowContent = windowContent;
            _windowContent.SizeChanged += OnWindowContentSizeChanged;
        }

        await ViewModel.LoadFormatsAsync();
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
