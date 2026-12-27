using DioriteManager.App.Services;
using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class LlmProfileEditorDialog : ContentDialog
{
    private FrameworkElement? _windowContent;

    public LlmProfileEditorViewModel ViewModel { get; }

    public LlmProfileEditorDialog(LlmProfileEditorViewModel viewModel)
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
            FormScrollViewer.MaxHeight = Math.Clamp(availableHeight - 170, 220, 560);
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

    private void OnApiKeyPasswordChanged(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox passwordBox)
        {
            ViewModel.ApiKey = passwordBox.Password;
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
