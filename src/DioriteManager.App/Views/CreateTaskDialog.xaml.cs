using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class CreateTaskDialog : ContentDialog
{
    public TaskEditorViewModel ViewModel { get; }

    public CreateTaskDialog(TaskEditorViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        StepSelector.SelectedItem = DownloadTabItem;
    }

    private void OnStepSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (ReferenceEquals(sender.SelectedItem, TranscriptionTabItem))
        {
            ViewModel.SelectedTab = TaskEditorTab.Transcribe;
        }
        else if (ReferenceEquals(sender.SelectedItem, TranslationTabItem))
        {
            ViewModel.SelectedTab = TaskEditorTab.Translate;
        }
        else
        {
            ViewModel.SelectedTab = TaskEditorTab.Download;
        }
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
