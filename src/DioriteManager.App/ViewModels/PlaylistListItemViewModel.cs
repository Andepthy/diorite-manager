using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Core.Abstractions;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DioriteManager.App.ViewModels;

public sealed partial class PlaylistListItemViewModel : ObservableObject
{
    private ImageSource? _thumbnailImage;
    private string? _thumbnailPath;

    public Guid Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial int VideoCount { get; set; }

    public ImageSource? ThumbnailImage
    {
        get => _thumbnailImage;
        private set
        {
            if (ReferenceEquals(_thumbnailImage, value))
            {
                return;
            }

            _thumbnailImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
            OnPropertyChanged(nameof(HasNoThumbnail));
        }
    }

    public bool HasThumbnail => ThumbnailImage is not null;

    public bool HasNoThumbnail => ThumbnailImage is null;

    public string VideoCountText => VideoCount > 0 ? VideoCount.ToString() : string.Empty;

    public string VideoCountBadgeText => $"{VideoCount} 个视频";

    public string CardAutomationName => $"{Name}，{VideoCountBadgeText}";

    public PlaylistListItemViewModel(PlaylistSummary summary)
    {
        Id = summary.Id;
        ApplySummary(summary);
    }

    public void ApplySummary(PlaylistSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (summary.Id != Id)
        {
            throw new ArgumentException("Playlist summary ID does not match this item.", nameof(summary));
        }

        Name = summary.Name;
        VideoCount = summary.VideoCount;

        if (string.Equals(_thumbnailPath, summary.ThumbnailPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _thumbnailPath = summary.ThumbnailPath;
        if (_thumbnailImage is BitmapImage previousBitmap)
        {
            previousBitmap.ImageFailed -= OnThumbnailImageFailed;
        }

        var thumbnail = LoadThumbnailImage(summary.ThumbnailPath);
        if (thumbnail is BitmapImage bitmap)
        {
            bitmap.ImageFailed += OnThumbnailImageFailed;
        }

        ThumbnailImage = thumbnail;
    }

    partial void OnVideoCountChanged(int value)
    {
        OnPropertyChanged(nameof(VideoCountText));
        OnPropertyChanged(nameof(VideoCountBadgeText));
        OnPropertyChanged(nameof(CardAutomationName));
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(CardAutomationName));
    }

    private static ImageSource? LoadThumbnailImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage
            {
                CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                DecodePixelWidth = 640
            };
            image.UriSource = new Uri(path, UriKind.Absolute);
            return image;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to load playlist thumbnail: {exception}");
            return null;
        }
    }

    private void OnThumbnailImageFailed(object sender, Microsoft.UI.Xaml.ExceptionRoutedEventArgs e)
    {
        System.Diagnostics.Debug.WriteLine($"Unable to decode playlist thumbnail: {e.ErrorMessage}");
        if (sender is BitmapImage bitmap)
        {
            bitmap.ImageFailed -= OnThumbnailImageFailed;
        }

        if (ReferenceEquals(sender, _thumbnailImage))
        {
            _thumbnailPath = null;
            ThumbnailImage = null;
        }
    }
}
