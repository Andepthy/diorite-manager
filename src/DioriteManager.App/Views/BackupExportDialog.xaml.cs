using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

public sealed partial class BackupExportDialog : ContentDialog
{
    public BackupExportViewModel ViewModel { get; }

    public BackupExportDialog(BackupExportViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }
}
