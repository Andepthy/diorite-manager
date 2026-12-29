using DioriteManager.App.Services;
using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DioriteManager.App.Views;

public sealed partial class TextReplacementRulesDialog : ContentDialog
{
    public TextReplacementRulesViewModel ViewModel { get; }

    public TextReplacementRulesDialog(TextReplacementRulesViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        FocusDismissalBehavior.Attach(DialogRoot, FocusSink);
    }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        SourceTextBox.Focus(FocusState.Programmatic);
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => Hide();

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Hide();
    }

    private async void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.SaveAsync())
        {
            SourceTextBox.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.HasSourceError)
        {
            SourceTextBox.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.HasReplacementError)
        {
            ReplacementTextBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnCancelEditClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CancelEdit();
        SourceTextBox.Focus(FocusState.Programmatic);
    }

    private void OnEditRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TextReplacementRuleItemViewModel rule })
        {
            ViewModel.BeginEdit(rule);
            SourceTextBox.Focus(FocusState.Programmatic);
            SourceTextBox.SelectAll();
        }
    }

    private async void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TextReplacementRuleItemViewModel rule })
        {
            await ViewModel.DeleteAsync(rule);
        }
    }
}
