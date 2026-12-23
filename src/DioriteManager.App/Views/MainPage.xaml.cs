using System.Collections.Specialized;
using System.ComponentModel;
using DioriteManager.App.ViewModels;
using DioriteManager.Application.Playlists;
using DioriteManager.Core.Playlists;
using DioriteManager.Core.Templates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;

namespace DioriteManager.App.Views;

/// <summary>
/// Main application shell page hosting the native navigation pane and detail content.
/// Code-behind is intentionally limited to UI lifecycle and ContentDialog presentation.
/// </summary>
public sealed partial class MainPage : Page
{
    private const string NewPlaylistNavigationTag = "NewPlaylist";
    private readonly List<NavigationViewItem> _playlistNavigationItems = [];
    private bool _isCreatePlaylistDialogOpen;
    private bool _initializationScheduled;
    private bool _isSynchronizingNavigationSelection;
    private bool _isTemplateEditorOpen;
    private bool _isLogDialogOpen;

    public MainPageViewModel ViewModel { get; }

    public MainPage()
    {
        ViewModel = App.Services.GetRequiredService<MainPageViewModel>();
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Playlists.CollectionChanged += OnPlaylistsCollectionChanged;
        SynchronizePlaylistNavigationItems();
        UpdatePlaylistViewControls();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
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
        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) ||
            e.PropertyName == nameof(MainPageViewModel.SelectedPlaylistItem))
        {
            SynchronizeNavigationSelection();
        }

        if (e.PropertyName == nameof(MainPageViewModel.IsPlaylistGridView))
        {
            UpdatePlaylistViewControls();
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

    public void ToggleNavigationPane()
    {
        ViewModel.IsNavigationPaneOpen = !ViewModel.IsNavigationPaneOpen;
    }

    private void OnPlaylistsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SynchronizePlaylistNavigationItems();
    }

    private void SynchronizePlaylistNavigationItems()
    {
        _isSynchronizingNavigationSelection = true;
        try
        {
            foreach (var oldItem in _playlistNavigationItems)
            {
                PlaylistNavigationGroup.MenuItems.Remove(oldItem);
            }

            _playlistNavigationItems.Clear();
            foreach (var playlist in ViewModel.Playlists)
            {
                var item = CreatePlaylistNavigationItem(playlist);
                _playlistNavigationItems.Add(item);
                PlaylistNavigationGroup.MenuItems.Add(item);
            }

            UpdateSelectedNavigationItem();
        }
        finally
        {
            _isSynchronizingNavigationSelection = false;
        }
    }

    private NavigationViewItem CreatePlaylistNavigationItem(PlaylistListItemViewModel playlist)
    {
        var item = new NavigationViewItem
        {
            Content = playlist,
            ContentTemplate = (DataTemplate)Resources["PlaylistNavigationContentTemplate"],
            Tag = playlist.Id,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(
            item,
            playlist.VideoCount > 0
                ? $"{playlist.Name}，{playlist.VideoCount} 个视频"
                : playlist.Name);
        ToolTipService.SetToolTip(item, playlist.Name);

        var editItem = new MenuFlyoutItem
        {
            Text = "编辑播放列表",
            Tag = playlist,
            Icon = new FontIcon { Glyph = "\uE70F" }
        };
        editItem.Click += OnEditPlaylistMenuClick;

        var deleteItem = new MenuFlyoutItem
        {
            Text = "删除播放列表",
            Tag = playlist,
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        deleteItem.Click += OnDeletePlaylistMenuClick;

        var menu = new MenuFlyout();
        menu.Items.Add(editItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(deleteItem);
        item.ContextFlyout = menu;
        return item;
    }

    private void SynchronizeNavigationSelection()
    {
        if (_isSynchronizingNavigationSelection)
        {
            return;
        }

        _isSynchronizingNavigationSelection = true;
        try
        {
            UpdateSelectedNavigationItem();
        }
        finally
        {
            _isSynchronizingNavigationSelection = false;
        }
    }

    private void UpdateSelectedNavigationItem()
    {
        object? target = ViewModel.ActiveSection switch
        {
            AppSection.Logs => LogsNavigationItem,
            AppSection.Templates => TemplatesNavigationItem,
            AppSection.Settings => SettingsNavigationItem,
            _ when ViewModel.SelectedPlaylistItem is { } selected => _playlistNavigationItems
                .FirstOrDefault(item => item.Tag is Guid id && id == selected.Id),
            _ => PlaylistNavigationGroup
        };

        if (!ReferenceEquals(AppNavigationView.SelectedItem, target))
        {
            AppNavigationView.SelectedItem = target;
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isSynchronizingNavigationSelection ||
            args.SelectedItemContainer is not NavigationViewItem item)
        {
            return;
        }

        // The navigation control already owns the selection and its indicator
        // transition. Do not write SelectedItem back while the ViewModel reacts
        // to this user-initiated change; a redundant write would cut the animation short.
        _isSynchronizingNavigationSelection = true;
        try
        {
            if (ReferenceEquals(item, PlaylistNavigationGroup))
            {
                ViewModel.ShowAllPlaylists();
                // WinUI collapses a selected parent item; keep the playlist
                // shortcuts visible while the home page is showing.
                PlaylistNavigationGroup.IsExpanded = true;
                DispatcherQueue.TryEnqueue(() => PlaylistNavigationGroup.IsExpanded = true);
            }
            else if (ReferenceEquals(item, LogsNavigationItem))
            {
                _ = ViewModel.NavigateToLogsCommand.ExecuteAsync(null);
            }
            else if (ReferenceEquals(item, TemplatesNavigationItem))
            {
                _ = ViewModel.NavigateToTemplatesCommand.ExecuteAsync(null);
            }
            else if (ReferenceEquals(item, SettingsNavigationItem))
            {
                ViewModel.NavigateToSettingsCommand.Execute(null);
            }
            else if (item.Tag is Guid playlistId)
            {
                ViewModel.SelectPlaylist(playlistId);
            }
        }
        finally
        {
            _isSynchronizingNavigationSelection = false;
        }
    }

    private void OnPlaylistGridViewClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsPlaylistGridView = true;
        UpdatePlaylistViewControls();
    }

    private void OnPlaylistListViewClick(object sender, RoutedEventArgs e)
    {
        ViewModel.IsPlaylistGridView = false;
        UpdatePlaylistViewControls();
    }

    private void UpdatePlaylistViewControls()
    {
        PlaylistGridViewToggle.IsChecked = ViewModel.IsPlaylistGridView;
        PlaylistListViewToggle.IsChecked = ViewModel.IsPlaylistListView;
    }

    private void OnPlaylistCardClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistListItemViewModel playlist)
        {
            ViewModel.SelectPlaylist(playlist.Id);
        }
    }

    private async void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem { Tag: string tag } &&
            tag == NewPlaylistNavigationTag)
        {
            await ShowCreatePlaylistDialogAsync();
        }
    }

    private async void OnCreatePlaylistClick(object sender, RoutedEventArgs e)
    {
        await ShowCreatePlaylistDialogAsync();
    }

    private async Task ShowCreatePlaylistDialogAsync()
    {
        if (_isCreatePlaylistDialogOpen)
        {
            return;
        }

        _isCreatePlaylistDialogOpen = true;
        try
        {
            var editorVm = await ViewModel.CreateEditorViewModelAsync();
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
        catch (Exception exception)
        {
            ViewModel.ShowError($"打开新建播放列表窗口失败：{exception.Message}");
        }
        finally
        {
            _isCreatePlaylistDialogOpen = false;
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
        if (sender is MenuFlyoutItem { Tag: PlaylistListItemViewModel item })
        {
            await ShowEditDialogAsync(item.Id);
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

    private async void OnCreateTranscriptionTaskMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var editor = ViewModel.CreateTranscriptionJobEditor(item);
        var dialog = new TranscriptionJobDialog(editor)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editor.CreatedJobId.HasValue)
        {
            await ViewModel.RefreshCurrentPlaylistAsync();
            ViewModel.ShowInfo($"已创建转录任务（{item.Title}）。");
        }
    }

    private void OnVideoRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Grid row &&
            row.Children.OfType<Button>().FirstOrDefault() is { Flyout: var menu } &&
            menu is not null)
        {
            // Reuse the row button's menu so right-click and the "..." button stay identical.
            row.ContextFlyout = menu;
        }
    }

    private async void OnOpenVideoMenuClick(object sender, RoutedEventArgs e)
    {
        await OpenVideoAssetAsync(sender, VideoAssetKind.Video);
    }

    private async void OnOpenDescriptionMenuClick(object sender, RoutedEventArgs e)
    {
        await OpenVideoAssetAsync(sender, VideoAssetKind.RawDescription);
    }

    private async void OnOpenEnglishSubtitleMenuClick(object sender, RoutedEventArgs e)
    {
        await OpenVideoAssetAsync(sender, VideoAssetKind.EnglishSubtitle);
    }

    private async void OnOpenChineseSubtitleMenuClick(object sender, RoutedEventArgs e)
    {
        await OpenVideoAssetAsync(sender, VideoAssetKind.ChineseSubtitle);
    }

    private async Task OpenVideoAssetAsync(object sender, VideoAssetKind kind)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            await ViewModel.OpenVideoAssetAsync(item, kind);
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

    private void OnCopyVideoUrlMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            CopyVideoText(item.Url, "该视频没有可用的 URL。", "已复制视频 URL。");
        }
    }

    private void OnCopyVideoTitleMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        if (string.Equals(item.Title, "(未知标题)", StringComparison.Ordinal))
        {
            ViewModel.ShowError("该视频尚未获取有效标题，请先执行“重新获取数据”。");
            return;
        }

        CopyVideoText(item.Title, "该视频没有可用的标题。", "已复制视频标题。");
    }

    private void OnCopyVideoDescriptionMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        if (!item.HasDetailsMetadata)
        {
            ViewModel.ShowError("尚未获取该视频的原始说明，请先在视频菜单中执行“重新获取数据”。");
            return;
        }

        CopyVideoText(item.Description, "该视频没有可复制的原始说明。", "已复制视频原始说明。");
    }

    private void OnCopyGeneratedDescriptionMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var rendered = ViewModel.RenderGeneratedDescription(item);
        if (!rendered.IsSuccess)
        {
            ViewModel.ShowError(rendered.ErrorMessage ?? "无法生成视频简介。");
            return;
        }

        CopyVideoText(rendered.Text, "模板生成的简介为空。", "已复制由模板生成的简介。");
    }

    private void OnCopyChaptersMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        if (!item.HasDetailsMetadata)
        {
            ViewModel.ShowError("尚未获取该视频的章节信息，请先在视频菜单中执行“重新获取数据”。");
            return;
        }

        CopyVideoText(
            item.Chapters.Count == 0 ? null : VideoChapterTextFormatter.Format(item.Chapters),
            "该视频没有章节目录。",
            "已复制章节时间戳。");
    }

    private async void OnRefreshVideoMetadataMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            await ViewModel.RefreshVideoMetadataAsync(item);
        }
    }

    private void CopyVideoText(string? text, string emptyMessage, string successMessage)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ViewModel.ShowError(emptyMessage);
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ViewModel.ShowInfo(successMessage);
        }
        catch (Exception exception)
        {
            ViewModel.ShowError($"复制到剪贴板失败：{exception.Message}");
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

        var confirmed = await ConfirmDestructiveActionAsync(
            "移除视频",
            "此操作不可撤销，将从播放列表中移除该条目。",
            $"确定从播放列表中移除“{item.Title}”吗？\n只会移除播放列表条目和对应的任务记录，不会删除磁盘上的视频、字幕或日志文件。",
            "移除");
        if (confirmed)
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

    private async void OnAddTemplateClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind })
        {
            return;
        }

        var templateKind = kind == "Prompt" ? TemplateKind.Prompt : TemplateKind.Text;
        await ShowTemplateEditorAsync(ViewModel.CreateTemplateEditorViewModel(templateKind));
    }

    private async void OnEditTemplateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TemplateListItemViewModel item })
        {
            await ShowTemplateEditorAsync(ViewModel.CreateTemplateEditorViewModel(item.Kind, item.Template));
        }
    }

    private async Task ShowTemplateEditorAsync(TemplateEditorViewModel editor)
    {
        if (_isTemplateEditorOpen)
        {
            return;
        }

        _isTemplateEditorOpen = true;
        try
        {
            var dialog = new TemplateEditorDialog(editor)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary && editor.SavedTemplate is { } saved)
            {
                await ViewModel.LoadTemplatesAsync();
                ViewModel.ShowInfo($"已保存模板“{saved.Name}”。");
            }
        }
        catch (Exception exception)
        {
            ViewModel.ShowError($"打开模板编辑窗口失败：{exception.Message}");
        }
        finally
        {
            _isTemplateEditorOpen = false;
        }
    }

    private async void OnDeleteTemplateClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TemplateListItemViewModel item })
        {
            return;
        }

        var confirmed = await ConfirmDestructiveActionAsync(
            "删除模板",
            "此操作不可撤销，将永久删除这个模板。",
            $"确定删除模板“{item.Name}”吗？\n已套用到播放列表的文本不会被修改。",
            "删除");
        if (confirmed)
        {
            await ViewModel.DeleteTemplateAsync(item);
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

        await ShowLogDialogAsync(ViewModel.CreateJobLogViewModel(
            job.Id,
            job.LogPath,
            "任务日志"));
    }

    private async void OnViewStepLogClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: JobStepListItemViewModel step } ||
            string.IsNullOrWhiteSpace(step.LogPath))
        {
            return;
        }

        foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper
                     .GetOpenPopupsForXamlRoot(XamlRoot).ToList())
        {
            popup.IsOpen = false;
        }

        await ShowLogDialogAsync(ViewModel.CreateJobLogViewModel(
            step.JobId,
            step.LogPath,
            $"步骤日志 · {step.StepTitle}"));
    }

    private async Task ShowLogDialogAsync(JobLogViewModel logViewModel)
    {
        if (_isLogDialogOpen)
        {
            return;
        }

        _isLogDialogOpen = true;
        try
        {
            var dialog = new JobLogDialog(logViewModel)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            ViewModel.ShowError($"打开任务日志失败：{exception.Message}");
        }
        finally
        {
            _isLogDialogOpen = false;
        }
    }

    private void OnJobCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: JobListItemViewModel job } card)
        {
            card.ContextFlyout = CreateJobContextMenu(job);
        }
    }

    private void OnJobMoreActionsClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: JobListItemViewModel job } button)
        {
            CreateJobContextMenu(job).ShowAt(button);
        }
    }

    private MenuFlyout CreateJobContextMenu(JobListItemViewModel job)
    {
        var deleteItem = new MenuFlyoutItem
        {
            Text = "删除",
            Tag = job,
            IsEnabled = job.CanDelete,
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        if (!job.CanDelete)
        {
            ToolTipService.SetToolTip(deleteItem, "任务仍处于活动状态，结束后可以删除。");
        }

        deleteItem.Click += OnDeleteJobClick;
        var menu = new MenuFlyout();
        menu.Items.Add(deleteItem);
        return menu;
    }

    private async void OnDeleteJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: JobListItemViewModel job })
        {
            return;
        }

        var confirmed = await ConfirmDestructiveActionAsync(
            "删除任务和日志",
            "此操作不可撤销，将永久删除任务记录和磁盘上的日志文件。",
            $"确定删除“{job.VideoTitle}”的这条任务吗？\n会删除数据库中的任务与步骤记录、任务日志和步骤日志；不会删除下载的视频、字幕，也不会更改视频的下载状态。",
            "删除");
        if (confirmed)
        {
            await ViewModel.DeleteJobAsync(job);
        }
    }

    private async Task ShowEditDialogAsync(Guid playlistId)
    {
        var detail = await ViewModel.GetPlaylistDetailForEditAsync(playlistId);
        if (detail is null)
        {
            return;
        }

        var editorVm = await ViewModel.CreateEditorViewModelAsync(detail);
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
        var confirmed = await ConfirmDestructiveActionAsync(
            "删除播放列表",
            "此操作不可撤销，将永久删除这个播放列表。",
            $"确定要从数据库中删除播放列表“{playlistName}”吗？\n会删除播放列表记录及对应的视频条目和任务记录，不会删除磁盘上的视频、字幕或日志文件。",
            "删除");
        if (confirmed)
        {
            await ViewModel.DeletePlaylistAsync(playlistId, playlistName);
        }
    }

    private async Task<bool> ConfirmDestructiveActionAsync(
        string title,
        string warningText,
        string message,
        string confirmButtonText)
    {
        var dialog = new DestructiveConfirmationDialog(title, warningText, message, confirmButtonText)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

}
