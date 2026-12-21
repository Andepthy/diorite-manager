using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Core.Abstractions;

namespace DioriteManager.App.ViewModels;

public sealed partial class PlaylistListItemViewModel : ObservableObject
{
    public Guid Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial int VideoCount { get; set; }

    public string VideoCountText => VideoCount > 0 ? VideoCount.ToString() : string.Empty;

    public PlaylistListItemViewModel(PlaylistSummary summary)
    {
        Id = summary.Id;
        Name = summary.Name;
        VideoCount = summary.VideoCount;
    }

    partial void OnVideoCountChanged(int value)
    {
        OnPropertyChanged(nameof(VideoCountText));
    }
}
