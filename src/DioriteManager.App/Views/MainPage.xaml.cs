using System.ComponentModel;
using DioriteManager.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Views;

/// <summary>
/// Main application shell page hosting the playlist sidebar and detail content.
/// Code-behind is intentionally limited to UI lifecycle and ContentDialog presentation.
/// </summary>
public sealed partial class MainPage : Page
{
    private bool _initializationScheduled;

    public MainPageViewModel ViewModel { get; }

    public MainPage()
    {
        ViewModel = App.Services.GetRequiredService<MainPageViewModel>();
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ApplySidebarVisualStates(useTransitions: false);

        if (_initializationScheduled)
        {
            return;
        }

        _initializationScheduled = true;

        // Let the first layout/render pass finish before the first database operation.
        // Starting EF migration directly inside Loaded can race WinUI's initial composition.
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            try
            {
                await ViewModel.InitializeAsync();
            }
            finally
            {
                _initializationScheduled = false;
            }
        }))
        {
            _initializationScheduled = false;
            ViewModel.ShowError("无法调度本地数据初始化，请重新打开应用后再试。");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainPageViewModel.IsSidebarOpen) ||
            e.PropertyName == nameof(MainPageViewModel.IsPlaylistListExpanded))
        {
            ApplySidebarVisualStates(useTransitions: true);
        }
    }

    private void ApplySidebarVisualStates(bool useTransitions)
    {
        VisualStateManager.GoToState(
            this,
            ViewModel.IsSidebarOpen ? "SidebarExpanded" : "SidebarCollapsed",
            useTransitions);
        VisualStateManager.GoToState(
            this,
            ViewModel.IsPlaylistListExpanded ? "PlaylistListExpanded" : "PlaylistListCollapsed",
            useTransitions);
    }

    private void OnPlaylistItemClick(object sender, ItemClickEventArgs e)
    {
        ViewModel.NavigateToPlaylistsCommand.Execute(null);
    }

    private async void OnCreatePlaylistClick(object sender, RoutedEventArgs e)
    {
        var editorVm = ViewModel.CreateEditorViewModel();
        var dialog = new CreateEditPlaylistDialog(editorVm)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editorVm.SavedPlaylist is { } created)
        {
            await ViewModel.RefreshPlaylistsAsync(created.Id);
            ViewModel.ShowInfo($"已创建播放列表“{created.Name}”。");
        }
    }

    private async void OnEditCurrentPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentPlaylist is not { } current)
        {
            return;
        }

        await ShowEditDialogAsync(current.Id);
    }

    private async void OnEditPlaylistMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: Guid id })
        {
            await ShowEditDialogAsync(id);
        }
    }

    private async void OnDeleteCurrentPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentPlaylist is not { } current)
        {
            return;
        }

        await ConfirmAndDeleteAsync(current.Id, current.Name);
    }

    private async void OnDeletePlaylistMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistListItemViewModel item })
        {
            await ConfirmAndDeleteAsync(item.Id, item.Name);
        }
    }

    private async Task ShowEditDialogAsync(Guid playlistId)
    {
        var detail = await ViewModel.GetPlaylistDetailForEditAsync(playlistId);
        if (detail is null)
        {
            return;
        }

        var editorVm = ViewModel.CreateEditorViewModel(detail);
        var dialog = new CreateEditPlaylistDialog(editorVm)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editorVm.SavedPlaylist is { } updated)
        {
            await ViewModel.RefreshPlaylistsAsync(updated.Id);
            ViewModel.ShowInfo($"已更新播放列表“{updated.Name}”。");
        }
    }

    private async Task ConfirmAndDeleteAsync(Guid playlistId, string playlistName)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "删除播放列表",
            Content = $"确定要从数据库中删除播放列表“{playlistName}”吗？\n此操作仅移除数据库记录，不会删除磁盘上的视频或字幕文件。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            CornerRadius = new CornerRadius(10)
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.DeletePlaylistAsync(playlistId, playlistName);
        }
    }
}
