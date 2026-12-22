using System.ComponentModel;
using DioriteManager.App.ViewModels;
using DioriteManager.Core.Playlists;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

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
        UpdateSettingsContentWidth();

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

        if ((e.PropertyName == nameof(MainPageViewModel.IsStatusOpen) && ViewModel.IsStatusOpen) ||
            (e.PropertyName == nameof(MainPageViewModel.StatusMessage) && ViewModel.IsStatusOpen))
        {
            PlayToastEntranceAnimation();
        }

        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) && ViewModel.IsSettingsSectionVisible)
        {
            DispatcherQueue.TryEnqueue(UpdateSettingsContentWidth);
        }
    }

    private void PlayToastEntranceAnimation()
    {
        ToastNotification.Opacity = 0;
        ToastTranslate.X = 22;

        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, ToastNotification);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation
        {
            From = 22,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, ToastTranslate);
        Storyboard.SetTargetProperty(slide, "X");

        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    private void OnSettingsScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSettingsContentWidth();
    }

    private void UpdateSettingsContentWidth()
    {
        var width = SettingsScrollViewer.ViewportWidth;
        if (width <= 0)
        {
            width = SettingsScrollViewer.ActualWidth;
        }

        if (width > 0)
        {
            SettingsContent.Width = width;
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

    private async void OnCreateDownloadTaskMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var editor = ViewModel.CreateDownloadJobEditor(item);
        var dialog = new CreateDownloadJobDialog(editor)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editor.CreatedJobId.HasValue)
        {
            await ViewModel.RefreshCurrentPlaylistAsync();
            ViewModel.ShowInfo($"已创建下载任务（{item.Title}）。");
        }
    }

    private async void OnEditVideoMetadataMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var editor = ViewModel.CreateVideoMetadataEditor(item);
        var dialog = new EditVideoMetadataDialog(editor)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editor.SavedDetail is { } updated)
        {
            ViewModel.ApplyPlaylistDetail(updated);
            ViewModel.ShowInfo("已保存视频元数据。");
        }
    }

    private async void OnMarkVideoCompletedMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            await ViewModel.SetVideoStatusAsync(item, PlaylistItemStatus.Completed);
        }
    }

    private async void OnMarkVideoNotDownloadedMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            await ViewModel.SetVideoStatusAsync(item, PlaylistItemStatus.NotDownloaded);
        }
    }

    private async void OnRemoveVideoMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "移除视频",
            Content = $"确定从播放列表中移除“{item.Title}”吗？\n只会移除播放列表条目，不会删除磁盘上的视频或字幕文件。",
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            CornerRadius = new CornerRadius(10)
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.RemoveVideoAsync(item);
        }
    }

    private async void OnCancelJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: JobListItemViewModel job })
        {
            await ViewModel.CancelJobAsync(job);
        }
    }

    private async void OnRetryJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: JobListItemViewModel job })
        {
            await ViewModel.RetryJobAsync(job);
        }
    }

    private async void OnViewJobLogClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: JobListItemViewModel job } ||
            string.IsNullOrWhiteSpace(job.LogPath))
        {
            return;
        }

        string logText;
        try
        {
            if (!File.Exists(job.LogPath))
            {
                ViewModel.ShowError("日志文件不存在或已被移除。");
                return;
            }

            logText = await File.ReadAllTextAsync(job.LogPath);
            if (logText.Length > 200_000)
            {
                logText = "…（仅显示末尾 200,000 个字符）…" + Environment.NewLine + logText[^200_000..];
            }
        }
        catch (Exception exception)
        {
            ViewModel.ShowError($"读取任务日志失败：{exception.Message}");
            return;
        }

        var logView = new TextBlock
        {
            Text = logText,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 12
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = $"任务日志 · 第 {job.AttemptNumber} 次尝试",
            CloseButtonText = "关闭",
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MinWidth = 480,
                MaxWidth = 760,
                MinHeight = 200,
                MaxHeight = 420,
                Content = logView
            },
            CornerRadius = new CornerRadius(10)
        };
        await dialog.ShowAsync();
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
