using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Backups;

namespace DioriteManager.App.ViewModels;

public sealed partial class BackupPlaylistOptionViewModel : ObservableObject
{
    public BackupPlaylistOptionViewModel(PlaylistListItemViewModel playlist)
    {
        Id = playlist.Id;
        Name = playlist.Name;
        Detail = $"{playlist.VideoCount} 个视频";
    }

    public Guid Id { get; }
    public string Name { get; }
    public string Detail { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;
}

public sealed partial class BackupExportViewModel : ObservableObject
{
    public ObservableCollection<BackupPlaylistOptionViewModel> Playlists { get; }

    [ObservableProperty]
    public partial bool IncludeLogs { get; set; }

    [ObservableProperty]
    public partial bool IncludeTextReplacementRules { get; set; } = true;

    public bool CanIncludeLogs => Playlists.Any(playlist => playlist.IsSelected);

    public bool CanExport => CanIncludeLogs;

    public BackupExportViewModel(IEnumerable<PlaylistListItemViewModel> playlists)
    {
        Playlists = new ObservableCollection<BackupPlaylistOptionViewModel>(
            playlists.OrderBy(playlist => playlist.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(playlist => new BackupPlaylistOptionViewModel(playlist)));
        foreach (var playlist in Playlists)
        {
            playlist.PropertyChanged += OnPlaylistPropertyChanged;
        }
    }

    public BackupSelection CreateSelection()
    {
        var selectedIds = Playlists
            .Where(playlist => playlist.IsSelected)
            .Select(playlist => playlist.Id)
            .ToList();
        return new BackupSelection(
            selectedIds,
            IncludeLogs && selectedIds.Count > 0,
            IncludeTextReplacementRules);
    }

    partial void OnIncludeLogsChanged(bool value) => OnPropertyChanged(nameof(CanExport));

    private void OnPlaylistPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupPlaylistOptionViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(CanIncludeLogs));
            OnPropertyChanged(nameof(CanExport));
        }
    }
}
