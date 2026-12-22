using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DioriteManager.Application.Playlists;
using DioriteManager.Core.Playlists;

namespace DioriteManager.App.ViewModels;

public sealed partial class PlaylistVideoRowViewModel : ObservableObject
{
    public Guid ItemId { get; }
    public string Code { get; }
    public string Title { get; }
    public string DurationText { get; }
    public string StatusText { get; }
    public string EtaText { get; }
    public string CustomCode { get; }
    public string CustomPlaceholder { get; }
    public string? Url { get; }
    public string ExternalId { get; }
    public string? Description { get; }
    public DateOnly? PublishedDate { get; }
    public IReadOnlyList<PlaylistVideoChapterDto> Chapters { get; }
    public bool HasDetailsMetadata { get; }

    [ObservableProperty]
    public partial bool IsRefreshingMetadata { get; set; }

    public PlaylistVideoRowViewModel(PlaylistVideoItemDto dto)
    {
        ItemId = dto.ItemId;
        VideoId = dto.VideoId;
        Code = string.IsNullOrWhiteSpace(dto.Code) ? "--" : dto.Code;
        Title = dto.Title;
        DurationText = FormatDuration(dto.Duration);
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

    public Guid VideoId { get; }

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
        PlaylistItemStatus.Transcribing => "转录中",
        PlaylistItemStatus.Translating => "翻译中",
        PlaylistItemStatus.Completed => "已完成",
        PlaylistItemStatus.Failed => "失败",
        PlaylistItemStatus.Cancelled => "已取消",
        PlaylistItemStatus.Interrupted => "已中断",
        _ => status.ToString()
    };
}
