using DioriteManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Dispatching;

namespace DioriteManager.App.Views;

public sealed partial class JobLogDialog : ContentDialog
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(700);
    private const double MouseWheelDeltaPerNotch = 120;
    private const double LinesPerWheelNotch = 3;

    private DispatcherQueueTimer? _refreshTimer;
    private CancellationTokenSource? _lifetime;
    private double _horizontalScrollTarget;
    private bool _hasPendingHorizontalScroll;

    public JobLogViewModel ViewModel { get; }

    public JobLogDialog(JobLogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        LogScrollViewer.ViewChanged += OnLogScrollViewerViewChanged;
    }

    private void OnLogContentPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            return;
        }

        var wheelDelta = e.GetCurrentPoint(LogScrollViewer).Properties.MouseWheelDelta;
        if (wheelDelta == 0)
        {
            return;
        }

        var lineHeight = LogTextBlock.LineHeight > 0 ? LogTextBlock.LineHeight : 20;
        var horizontalDelta = wheelDelta / MouseWheelDeltaPerNotch * lineHeight * LinesPerWheelNotch;
        var currentTarget = _hasPendingHorizontalScroll
            ? _horizontalScrollTarget
            : LogScrollViewer.HorizontalOffset;
        var targetOffset = Math.Clamp(
            currentTarget - horizontalDelta,
            0,
            LogScrollViewer.ScrollableWidth);
        _horizontalScrollTarget = targetOffset;
        _hasPendingHorizontalScroll = true;
        LogScrollViewer.ChangeView(targetOffset, null, null, disableAnimation: false);
        e.Handled = true;
    }

    private void OnLogScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate)
        {
            _hasPendingHorizontalScroll = false;
        }
    }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _lifetime = new CancellationTokenSource();
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = RefreshInterval;
        _refreshTimer.IsRepeating = true;
        _refreshTimer.Tick += OnRefreshTimerTick;
        _ = RefreshAsync(followTail: true);
    }

    private async void OnRefreshTimerTick(DispatcherQueueTimer sender, object args)
    {
        await RefreshAsync(followTail: null);
    }

    private async Task RefreshAsync(bool? followTail)
    {
        if (_lifetime is not { IsCancellationRequested: false } lifetime)
        {
            return;
        }

        var shouldFollowTail = followTail ??
            (LogScrollViewer.ScrollableHeight <= 0 ||
             LogScrollViewer.VerticalOffset >= LogScrollViewer.ScrollableHeight - 24);
        var previousText = ViewModel.LogText;
        await ViewModel.RefreshAsync(lifetime.Token);
        if (lifetime.IsCancellationRequested)
        {
            return;
        }

        if (ViewModel.LogText != previousText && shouldFollowTail)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (LogScrollViewer.ScrollableHeight > 0)
                {
                    LogScrollViewer.ChangeView(null, LogScrollViewer.ScrollableHeight, null, disableAnimation: true);
                }
            });
        }

        if (ViewModel.IsLive)
        {
            if (_refreshTimer is { IsRunning: false })
            {
                _refreshTimer.Start();
            }
        }
        else
        {
            _refreshTimer?.Stop();
        }
    }

    private async void OnOpenFileButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            await ViewModel.OpenFileAsync(_lifetime?.Token ?? CancellationToken.None);
            args.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        if (_refreshTimer is not null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTimerTick;
            _refreshTimer = null;
        }

        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
    }
}
