using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Playlists;
using DioriteManager.Core.Playlists;

namespace DioriteManager.App.ViewModels;

public sealed partial class PlaylistVideoRowViewModel : ObservableObject
{
    public Guid ItemId { get; }
    public Guid VideoId { get; private set; }

    [ObservableProperty]
    public partial string Code { get; set; } = "--";

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DurationText { get; set; } = "--:--";

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial PlaylistItemStatus Status { get; set; } = PlaylistItemStatus.NotDownloaded;

    public bool IsStatusSecondary => Status == PlaylistItemStatus.NotDownloaded;

    public bool IsStatusPrimary => Status is PlaylistItemStatus.Queued or PlaylistItemStatus.Downloading or
        PlaylistItemStatus.Transcribing or PlaylistItemStatus.Translating;

    public bool IsStatusCompleted => Status == PlaylistItemStatus.Completed;

    public bool IsStatusFailure => Status is PlaylistItemStatus.Failed or PlaylistItemStatus.Cancelled or
        PlaylistItemStatus.Interrupted;

    partial void OnStatusChanged(PlaylistItemStatus value)
    {
        OnPropertyChanged(nameof(IsStatusSecondary));
        OnPropertyChanged(nameof(IsStatusPrimary));
        OnPropertyChanged(nameof(IsStatusCompleted));
        OnPropertyChanged(nameof(IsStatusFailure));
    }

    [ObservableProperty]
    public partial string EtaText { get; set; } = string.Empty;

    public string CustomCode { get; private set; } = string.Empty;
    public string CustomPlaceholder { get; private set; } = string.Empty;
    public string? Url { get; private set; }
    public string ExternalId { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public DateOnly? PublishedDate { get; private set; }
    public IReadOnlyList<PlaylistVideoChapterDto> Chapters { get; private set; } = [];
    public bool HasDetailsMetadata { get; private set; }

    [ObservableProperty]
    public partial bool IsRefreshingMetadata { get; set; }

    public PlaylistVideoRowViewModel(PlaylistVideoItemDto dto)
    {
        ItemId = dto.ItemId;
        Apply(dto);
    }

    public void Apply(PlaylistVideoItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (dto.ItemId != ItemId)
        {
            throw new ArgumentException("Video item ID does not match this row.", nameof(dto));
        }

        VideoId = dto.VideoId;
        Code = string.IsNullOrWhiteSpace(dto.Code) ? "--" : dto.Code;
        Title = dto.Title;
        DurationText = FormatDuration(dto.Duration);
        Status = dto.Status;
        StatusText = FormatStatus(dto.Status, dto.DownloadProgressPercent);
        EtaText = string.IsNullOrWhiteSpace(dto.EtaText) ? string.Empty : dto.EtaText;
        CustomCode = dto.IsCodeCustom ? dto.Code : string.Empty;
        CustomPlaceholder = dto.CustomPlaceholder ?? string.Empty;
        Url = dto.Url;
        ExternalId = dto.ExternalId ?? string.Empty;
        Description = dto.Description;
        PublishedDate = dto.PublishedDate;
        Chapters = dto.Chapters ?? [];
        HasDetailsMetadata = dto.DetailsUpdatedAtUtc.HasValue;
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (!duration.HasValue)
        {
            return "--:--";
        }

        var d = duration.Value;
        return d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:D2}:{d.Seconds:D2}"
            : $"{d.Minutes}:{d.Seconds:D2}";
    }

    private static string FormatStatus(PlaylistItemStatus status, double? downloadProgress) => status switch
    {
        PlaylistItemStatus.NotDownloaded => "未下载",
        PlaylistItemStatus.Queued => "排队中",
        PlaylistItemStatus.Downloading when downloadProgress.HasValue =>
            $"下载中 ({downloadProgress.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)",
        PlaylistItemStatus.Downloading => "下载中",
        PlaylistItemStatus.Transcribing when downloadProgress.HasValue =>
            $"转录中 ({downloadProgress.Value.ToString("0.0", CultureInfo.InvariantCulture)}%)",
        PlaylistItemStatus.Transcribing => "转录中",
        PlaylistItemStatus.Translating => "翻译中",
        PlaylistItemStatus.Completed => "已完成",
        PlaylistItemStatus.Failed => "失败",
        PlaylistItemStatus.Cancelled => "已取消",
        PlaylistItemStatus.Interrupted => "已中断",
        _ => status.ToString()
    };
}
