using System.Collections.Specialized;
using System.ComponentModel;
using DioriteManager.App.ViewModels;
using DioriteManager.Application.Backups;
using DioriteManager.Application.Playlists;
using DioriteManager.Core.Playlists;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.ViewManagement;

namespace DioriteManager.App.Views;

/// <summary>
/// Main application shell page hosting the native navigation pane and detail content.
/// Code-behind is intentionally limited to UI lifecycle and ContentDialog presentation.
/// </summary>
public sealed partial class MainPage : Page
{
    private const string NewPlaylistNavigationTag = "NewPlaylist";
    private const int DynamicPlaylistMenuOffset = 2;
    // Wide windows keep the settings column and the log list readable instead of stretching edge to edge.
    private const double MaxContentColumnWidth = 1000;
    // Toast slides in from / out toward the right edge; keep the offset on the 4px grid.
    private const double ToastSlideOffset = 16;
    private static readonly TimeSpan ToastEnterFadeDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan ToastEnterSlideDuration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan ToastExitFadeDuration = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan ToastExitSlideDuration = TimeSpan.FromMilliseconds(150);
    private readonly List<NavigationViewItem> _playlistNavigationItems = [];
    private Storyboard? _toastStoryboard;
    private bool? _animationsEnabled;
    private bool _isToastClosing;
    private bool _suppressToastClosing;
    private bool _isCreatePlaylistDialogOpen;
    private bool _initializationScheduled;
    private bool _isSynchronizingNavigationSelection;
    private bool _isLogDialogOpen;
    private bool _isTextReplacementDialogOpen;

    public MainPageViewModel ViewModel { get; }

    public MainPage()
    {
        ViewModel = App.Services.GetRequiredService<MainPageViewModel>();
        InitializeComponent();
        UpdatePlaylistHomeEntry();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Playlists.CollectionChanged += OnPlaylistsCollectionChanged;
        SynchronizePlaylistNavigationItems();
        UpdatePlaylistViewControls();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        UpdateSettingsContentWidth();
        UpdateLogsContentWidth();
        UpdateTextToolsContentWidth();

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
        if (e.PropertyName == nameof(MainPageViewModel.IsNavigationPaneOpen))
        {
            UpdatePlaylistHomeEntry();
        }

        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) ||
            e.PropertyName == nameof(MainPageViewModel.SelectedPlaylistItem))
        {
            SynchronizeNavigationSelection();
        }

        if (e.PropertyName == nameof(MainPageViewModel.IsPlaylistGridView))
        {
            UpdatePlaylistViewControls();
        }

        if (e.PropertyName == nameof(MainPageViewModel.IsStatusOpen))
        {
            if (ViewModel.IsStatusOpen)
            {
                ShowToast();
            }
            else
            {
                CloseToast();
            }
        }

        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) && ViewModel.IsSettingsSectionVisible)
        {
            DispatcherQueue.TryEnqueue(UpdateSettingsContentWidth);
        }

        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) && ViewModel.IsLogsSectionVisible)
        {
            DispatcherQueue.TryEnqueue(UpdateLogsContentWidth);
        }

        if (e.PropertyName == nameof(MainPageViewModel.ActiveSection) && ViewModel.IsTextToolsSectionVisible)
        {
            DispatcherQueue.TryEnqueue(UpdateTextToolsContentWidth);
        }
    }

    private void UpdatePlaylistHomeEntry()
    {
        // When the full pane is visible, the "播放列表" group itself is the home entry.
        // The explicit child is only needed in the closed compact pane's child flyout.
        var isPaneOpen = ViewModel.IsNavigationPaneOpen;
        PlaylistNavigationGroup.SelectsOnInvoked = isPaneOpen;
        AllPlaylistsNavigationItem.Visibility = isPaneOpen
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (ViewModel.ActiveSection == AppSection.Playlists && ViewModel.SelectedPlaylistItem is null)
        {
            SynchronizeNavigationSelection();
        }
    }

    private void ShowToast()
    {
        CancelToastStoryboard();
        _isToastClosing = false;

        ToastNotification.IsOpen = true;

        if (!AreAnimationsEnabled())
        {
            ToastNotification.Opacity = 1;
            ToastTranslate.X = 0;
            return;
        }

        ToastNotification.Opacity = 0;
        ToastTranslate.X = ToastSlideOffset;
        var storyboard = BuildToastStoryboard(isClosing: false);
        _toastStoryboard = storyboard;
        storyboard.Begin();
    }

    private void CloseToast()
    {
        if (!ToastNotification.IsOpen || _isToastClosing)
        {
            return;
        }

        BeginToastCloseAnimation();
    }

    private void BeginToastCloseAnimation()
    {
        CancelToastStoryboard();
        _isToastClosing = true;

        if (!AreAnimationsEnabled())
        {
            CompleteToastClose();
            return;
        }

        var storyboard = BuildToastStoryboard(isClosing: true);
        storyboard.Completed += OnToastCloseStoryboardCompleted;
        _toastStoryboard = storyboard;
        storyboard.Begin();
    }

    private void OnToastClosing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        if (_suppressToastClosing)
        {
            return;
        }

        // The close button closes the InfoBar before the ViewModel is notified; defer the
        // actual close so the exit transition can finish first.
        args.Cancel = true;
        if (!_isToastClosing)
        {
            BeginToastCloseAnimation();
        }
    }

    private void OnToastCloseStoryboardCompleted(object? sender, object e)
    {
        if (sender is Storyboard storyboard)
        {
            storyboard.Completed -= OnToastCloseStoryboardCompleted;
        }

        CompleteToastClose();
    }

    private void CompleteToastClose()
    {
        CancelToastStoryboard();
        _isToastClosing = false;

        _suppressToastClosing = true;
        try
        {
            ToastNotification.IsOpen = false;
        }
        finally
        {
            _suppressToastClosing = false;
        }

        ToastNotification.Opacity = 0;
        ToastTranslate.X = ToastSlideOffset;
    }

    private void CancelToastStoryboard()
    {
        if (_toastStoryboard is null)
        {
            return;
        }

        _toastStoryboard.Completed -= OnToastCloseStoryboardCompleted;
        _toastStoryboard.Stop();
        _toastStoryboard = null;
    }

    private Storyboard BuildToastStoryboard(bool isClosing)
    {
        var storyboard = new Storyboard();

        var fade = new DoubleAnimation
        {
            From = isClosing ? 1 : 0,
            To = isClosing ? 0 : 1,
            Duration = new Duration(isClosing ? ToastExitFadeDuration : ToastEnterFadeDuration),
            EasingFunction = new CubicEase
            {
                EasingMode = isClosing ? EasingMode.EaseIn : EasingMode.EaseOut
            }
        };
        Storyboard.SetTarget(fade, ToastNotification);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation
        {
            From = isClosing ? 0 : ToastSlideOffset,
            To = isClosing ? ToastSlideOffset : 0,
            Duration = new Duration(isClosing ? ToastExitSlideDuration : ToastEnterSlideDuration),
            EasingFunction = new CubicEase
            {
                EasingMode = isClosing ? EasingMode.EaseIn : EasingMode.EaseOut
            }
        };
        Storyboard.SetTarget(slide, ToastTranslate);
        Storyboard.SetTargetProperty(slide, "X");

        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        return storyboard;
    }

    private bool AreAnimationsEnabled()
    {
        if (_animationsEnabled is null)
        {
            try
            {
                _animationsEnabled = new UISettings().AnimationsEnabled;
            }
            catch (Exception exception)
            {
                // Fall back to animating when the system setting cannot be queried.
                System.Diagnostics.Debug.WriteLine($"Unable to read system animation settings: {exception}");
                _animationsEnabled = true;
            }
        }

        return _animationsEnabled.Value;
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
            SettingsContent.Width = Math.Min(width, MaxContentColumnWidth);
        }
    }

    private void OnLogsSectionSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLogsContentWidth();
    }

    private void UpdateLogsContentWidth()
    {
        var width = LogsSection.ActualWidth;
        if (width > 0)
        {
            LogsContent.Width = Math.Min(width, MaxContentColumnWidth);
        }
    }

    private void OnTextToolsSectionSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTextToolsContentWidth();
    }

    private void OnTextToolsScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTextToolsContentWidth();
    }

    private void UpdateTextToolsContentWidth()
    {
        var width = TextToolsScrollViewer.ViewportWidth;
        if (width <= 0)
        {
            width = TextToolsScrollViewer.ActualWidth;
        }

        if (width > 0)
        {
            TextToolsContent.Width = Math.Min(width, MaxContentColumnWidth);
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
            var desiredIds = ViewModel.Playlists.Select(playlist => playlist.Id).ToHashSet();
            for (var index = _playlistNavigationItems.Count - 1; index >= 0; index--)
            {
                var item = _playlistNavigationItems[index];
                if (item.Tag is Guid id && desiredIds.Contains(id))
                {
                    continue;
                }

                PlaylistNavigationGroup.MenuItems.Remove(item);
                _playlistNavigationItems.RemoveAt(index);
                if (item.Content is PlaylistListItemViewModel removed)
                {
                    removed.PropertyChanged -= OnPlaylistNavigationItemPropertyChanged;
                }
            }

            for (var desiredIndex = 0; desiredIndex < ViewModel.Playlists.Count; desiredIndex++)
            {
                var playlist = ViewModel.Playlists[desiredIndex];
                var existingIndex = _playlistNavigationItems.FindIndex(
                    item => item.Tag is Guid id && id == playlist.Id);
                if (existingIndex < 0)
                {
                    var item = CreatePlaylistNavigationItem(playlist);
                    _playlistNavigationItems.Insert(desiredIndex, item);
                    PlaylistNavigationGroup.MenuItems.Insert(DynamicPlaylistMenuOffset + desiredIndex, item);
                    continue;
                }

                if (existingIndex != desiredIndex)
                {
                    var item = _playlistNavigationItems[existingIndex];
                    _playlistNavigationItems.RemoveAt(existingIndex);
                    PlaylistNavigationGroup.MenuItems.Remove(item);
                    _playlistNavigationItems.Insert(desiredIndex, item);
                    PlaylistNavigationGroup.MenuItems.Insert(DynamicPlaylistMenuOffset + desiredIndex, item);
                }

                UpdatePlaylistNavigationItemPresentation(_playlistNavigationItems[desiredIndex], playlist);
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
        UpdatePlaylistNavigationItemPresentation(item, playlist);
        playlist.PropertyChanged += OnPlaylistNavigationItemPropertyChanged;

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

    private void OnPlaylistNavigationItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName == nameof(PlaylistListItemViewModel.CardAutomationName))
        {
            if (sender is PlaylistListItemViewModel playlist &&
                _playlistNavigationItems.FirstOrDefault(
                    item => item.Tag is Guid id && id == playlist.Id) is { } item)
            {
                UpdatePlaylistNavigationItemPresentation(item, playlist);
            }
        }
    }

    private static void UpdatePlaylistNavigationItemPresentation(
        NavigationViewItem item,
        PlaylistListItemViewModel playlist)
    {
        AutomationProperties.SetName(
            item,
            playlist.VideoCount > 0
                ? $"{playlist.Name}，{playlist.VideoCount} 个视频"
                : playlist.Name);
        ToolTipService.SetToolTip(item, playlist.Name);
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
        var target = GetCurrentNavigationTarget();

        if (!ReferenceEquals(AppNavigationView.SelectedItem, target))
        {
            AppNavigationView.SelectedItem = target;
        }
    }

    private object? GetCurrentNavigationTarget() => ViewModel.ActiveSection switch
    {
        AppSection.Logs => LogsNavigationItem,
        AppSection.Settings => SettingsNavigationItem,
        AppSection.TextTools => TextToolsNavigationItem,
        _ when ViewModel.SelectedPlaylistItem is { } selected => _playlistNavigationItems
            .FirstOrDefault(item => item.Tag is Guid id && id == selected.Id),
        _ => ViewModel.IsNavigationPaneOpen ? PlaylistNavigationGroup : AllPlaylistsNavigationItem
    };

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
            if (ReferenceEquals(item, AllPlaylistsNavigationItem))
            {
                ViewModel.ShowAllPlaylists();
            }
            else if (ReferenceEquals(item, PlaylistNavigationGroup))
            {
                if (ViewModel.IsNavigationPaneOpen)
                {
                    ViewModel.ShowAllPlaylists();
                    // Selecting the parent makes NavigationView collapse it. Keep the
                    // playlist shortcuts visible while the home entry is selected.
                    PlaylistNavigationGroup.IsExpanded = true;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ViewModel.IsNavigationPaneOpen)
                        {
                            PlaylistNavigationGroup.IsExpanded = true;
                        }
                    });
                }
            }
            else if (ReferenceEquals(item, LogsNavigationItem))
            {
                _ = ViewModel.NavigateToLogsCommand.ExecuteAsync(null);
            }
            else if (ReferenceEquals(item, SettingsNavigationItem))
            {
                ViewModel.NavigateToSettingsCommand.Execute(null);
            }
            else if (ReferenceEquals(item, TextToolsNavigationItem))
            {
                ViewModel.NavigateToTextToolsCommand.Execute(null);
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

    private async void OnCreateTaskMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var editor = ViewModel.CreateTaskEditor(item);
        var dialog = new CreateTaskDialog(editor)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && editor.CreatedJobId.HasValue)
        {
            await ViewModel.RefreshCurrentPlaylistAsync();
            ViewModel.ShowInfo($"已创建任务（{item.Title}）。");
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

    private async void OnCopyVideoUrlMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            await CopyVideoTextAsync(item.Url, "该视频没有可用的 URL。", "已复制视频 URL。");
        }
    }

    private async void OnCopyVideoTitleMenuClick(object sender, RoutedEventArgs e)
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

        await CopyVideoTextAsync(item.Title, "该视频没有可用的标题。", "已复制视频标题。");
    }

    private async void OnCopyVideoDescriptionMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        if (!item.HasDetailsMetadata)
        {
            if (!await ViewModel.EnsureVideoMetadataAsync(item))
            {
                return;
            }
        }

        await CopyVideoTextAsync(item.Description, "该视频没有可复制的原始说明。", "已复制视频原始说明。");
    }

    private async void OnCopyGeneratedDescriptionMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        var rendered = ViewModel.RenderGeneratedDescription(item);
        if (!rendered.IsSuccess &&
            !item.HasDetailsMetadata &&
            rendered.ErrorMessage?.Contains("发布日期", StringComparison.Ordinal) == true)
        {
            if (!await ViewModel.EnsureVideoMetadataAsync(item))
            {
                return;
            }

            rendered = ViewModel.RenderGeneratedDescription(item);
        }

        if (!rendered.IsSuccess)
        {
            ViewModel.ShowError(rendered.ErrorMessage ?? "无法生成视频简介。");
            return;
        }

        await CopyVideoTextAsync(rendered.Text, "模板生成的简介为空。", "已复制由模板生成的简介。");
    }

    private async void OnCopyChaptersMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: PlaylistVideoRowViewModel item })
        {
            return;
        }

        if (!item.HasDetailsMetadata)
        {
            if (!await ViewModel.EnsureVideoMetadataAsync(item))
            {
                return;
            }
        }

        await CopyVideoTextAsync(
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

    private async Task CopyVideoTextAsync(string? text, string emptyMessage, string successMessage)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ViewModel.ShowError(emptyMessage);
            return;
        }

        const int maxAttempts = 4;
        Exception? lastException = null;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                var package = new DataPackage();
                package.SetText(text);
                Clipboard.SetContent(package);
                Clipboard.Flush();
                ViewModel.ShowInfo(successMessage);
                return;
            }
            catch (Exception exception)
            {
                lastException = exception;
                System.Diagnostics.Debug.WriteLine(
                    $"Clipboard copy attempt {attempt + 1}/{maxAttempts} failed: {exception}");
                if (attempt + 1 < maxAttempts)
                {
                    // Clipboard ownership can be briefly held by another process.
                    // Retry without blocking the UI thread before reporting failure.
                    await Task.Delay(TimeSpan.FromMilliseconds(70 * (attempt + 1)));
                }
            }
        }

        ViewModel.ShowError($"复制到剪贴板失败：{DescribeException(lastException!)}");
    }

    private static string DescribeException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message))
            {
                return current.Message;
            }
        }

        return $"{exception.GetType().Name}（HRESULT 0x{exception.HResult:X8}）";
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

    private async void OnDeleteJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: JobListItemViewModel job })
        {
            return;
        }

        var confirmed = await ConfirmDestructiveActionAsync(
            "删除任务和日志",
            "此操作不可撤销，将永久删除任务记录和磁盘上的日志文件。",
            $"确定删除“{job.VideoTitle}”的这条任务吗？\n会删除数据库中的任务记录和任务日志；不会删除下载的视频、字幕，也不会更改视频的下载状态。",
            "删除");
        if (confirmed)
        {
            await ViewModel.DeleteJobAsync(job);
        }
    }

    private async void OnExportBackupClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBackupBusy)
        {
            return;
        }

        var exportViewModel = ViewModel.CreateBackupExportViewModel();
        var dialog = new BackupExportDialog(exportViewModel)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ExportBackupAsync(exportViewModel.CreateSelection());
        }
    }

    private async void OnAddLlmProfileClick(object sender, RoutedEventArgs e) =>
        await ShowLlmProfileEditorAsync(null);

    private async void OnEditLlmProfileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LlmProfileListItemViewModel profile })
        {
            await ShowLlmProfileEditorAsync(profile.Id);
        }
    }

    private async Task ShowLlmProfileEditorAsync(Guid? profileId)
    {
        var editor = ViewModel.Settings.CreateLlmProfileEditor(profileId);
        var dialog = new LlmProfileEditorDialog(editor)
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };
        await dialog.ShowAsync();
    }

    private async void OnDeleteLlmProfileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LlmProfileListItemViewModel profile })
        {
            return;
        }

        var confirmed = await ConfirmDestructiveActionAsync(
            "删除 LLM 配置",
            "此操作不可撤销，将删除该配置和其中保存的 API Key。",
            $"确定删除 LLM 配置“{profile.Name}”吗？\n已创建或重试中的任务如果仍引用该配置，会因缺少 API Key 而失败。",
            "删除");
        if (!confirmed)
        {
            return;
        }

        var result = await ViewModel.Settings.DeleteLlmProfileAsync(profile.Id);
        if (!result.IsSuccess && !string.IsNullOrWhiteSpace(result.GeneralError))
        {
            ViewModel.ShowError(result.GeneralError);
        }
    }

    private async void OnManageTextReplacementClick(object sender, RoutedEventArgs e) =>
        await ShowTextReplacementRulesDialogAsync();

    private async Task ShowTextReplacementRulesDialogAsync()
    {
        if (_isTextReplacementDialogOpen)
        {
            return;
        }

        _isTextReplacementDialogOpen = true;
        try
        {
            var editor = ViewModel.Settings.CreateTextReplacementRulesEditor();
            var dialog = new TextReplacementRulesDialog(editor)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _isTextReplacementDialogOpen = false;
        }
    }

    private async void OnImportBackupClick(object sender, RoutedEventArgs e)
    {
        await ViewModel.ImportBackupAsync(ConfirmBackupOverwriteAsync);
    }

    private async Task<bool> ConfirmBackupOverwriteAsync(IReadOnlyList<BackupPlaylistConflict> conflicts)
    {
        var localPlaylists = conflicts
            .GroupBy(conflict => conflict.LocalPlaylistId)
            .Select(group =>
            {
                var first = group.First();
                var reasons = new List<string>();
                if (group.Any(conflict => conflict.IdMatches))
                {
                    reasons.Add("同一播放列表");
                }

                if (group.Any(conflict => conflict.NameMatches))
                {
                    reasons.Add("同名");
                }

                return $"“{first.LocalPlaylistName}”（{string.Join("、", reasons)}）";
            })
            .ToList();
        const int maxListed = 6;
        var listed = localPlaylists.Count > maxListed
            ? string.Join("\n", localPlaylists.Take(maxListed)) +
              $"\n… 以及另外 {localPlaylists.Count - maxListed} 个本地播放列表"
            : string.Join("\n", localPlaylists);
        var message =
            $"备份中包含与本地冲突的播放列表：\n{listed}\n\n" +
            "覆盖会删除这些本地播放列表及其当前的视频条目与任务记录，并替换为备份中的内容；" +
            "备份包含任务日志时，被覆盖播放列表的任务日志会替换为备份中的版本。\n" +
            "本地磁盘上的视频和字幕文件不会被删除。此操作不可撤销。";
        return await ConfirmDestructiveActionAsync(
            "覆盖本地播放列表",
            "此操作不可撤销，将删除并替换冲突的本地播放列表。",
            message,
            "覆盖");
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
