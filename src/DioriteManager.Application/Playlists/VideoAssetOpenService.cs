using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Downloads;

namespace DioriteManager.Application.Playlists;

public enum VideoAssetKind
{
    Video,
    RawDescription,
    EnglishSubtitle,
    ChineseSubtitle
}

public sealed record VideoAssetOpenRequest(
    VideoAssetKind Kind,
    string? WorkingDirectory,
    string? SubtitleDirectory,
    string ExternalId,
    string Title,
    string Code);

public sealed record VideoAssetOpenResult(bool IsSuccess, string? ErrorMessage)
{
    public static VideoAssetOpenResult Success => new(true, null);

    public static VideoAssetOpenResult Failure(string errorMessage) => new(false, errorMessage);
}

public interface IVideoAssetOpenService
{
    Task<VideoAssetOpenResult> OpenAsync(
        VideoAssetOpenRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Locates a video's sidecar files by its platform id / playlist code and opens the
/// unique match, the containing directory for multiple matches, or reports a missing file.
/// </summary>
public sealed class VideoAssetOpenService : IVideoAssetOpenService
{
    private readonly IFileLauncher _fileLauncher;
    private readonly IFolderLauncher _folderLauncher;

    public VideoAssetOpenService(IFileLauncher fileLauncher, IFolderLauncher folderLauncher)
    {
        _fileLauncher = fileLauncher;
        _folderLauncher = folderLauncher;
    }

    public async Task<VideoAssetOpenResult> OpenAsync(
        VideoAssetOpenRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var lookup = Locate(request);
        if (lookup.ErrorMessage is not null)
        {
            return VideoAssetOpenResult.Failure(lookup.ErrorMessage);
        }

        if (lookup.Candidates.Count == 0)
        {
            return VideoAssetOpenResult.Failure(request.Kind switch
            {
                VideoAssetKind.Video => "未找到该视频的本地文件。",
                VideoAssetKind.RawDescription => "未找到该视频的原始说明文件。",
                VideoAssetKind.EnglishSubtitle => "未找到该视频的英文字幕文件。",
                VideoAssetKind.ChineseSubtitle => "未找到该视频的中文字幕文件。",
                _ => "未找到要打开的文件。"
            });
        }

        if (lookup.Candidates.Count > 1)
        {
            var (folderSuccess, folderError) =
                await _folderLauncher.OpenFolderAsync(lookup.RootDirectory!, cancellationToken);
            return folderSuccess
                ? VideoAssetOpenResult.Success
                : VideoAssetOpenResult.Failure(folderError ?? "打开文件夹失败。");
        }

        var (fileSuccess, fileError) =
            await _fileLauncher.OpenFileAsync(lookup.Candidates[0], cancellationToken);
        return fileSuccess
            ? VideoAssetOpenResult.Success
            : VideoAssetOpenResult.Failure(fileError ?? "打开文件失败。");
    }

    public static VideoAssetLookup Locate(VideoAssetOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var isSubtitle = request.Kind is VideoAssetKind.EnglishSubtitle or VideoAssetKind.ChineseSubtitle;
        var root = isSubtitle ? request.SubtitleDirectory : request.WorkingDirectory;
        var rootLabel = isSubtitle ? "字幕文件夹" : "工作文件夹";
        if (string.IsNullOrWhiteSpace(root))
        {
            return VideoAssetLookup.Failure($"尚未配置{rootLabel}。");
        }

        if (!Directory.Exists(root))
        {
            return VideoAssetLookup.Failure($"{rootLabel}不存在。");
        }

        IReadOnlyList<string> candidates;
        var lookupRoot = root;
        try
        {
            if (isSubtitle)
            {
                var code = request.Code.Trim();
                if (!IsSafeFileStem(code))
                {
                    return VideoAssetLookup.Failure("该视频没有可用于定位字幕文件的代码。");
                }

                var expectedName = request.Kind == VideoAssetKind.EnglishSubtitle
                    ? $"{code}.srt"
                    : $"{code}-zh.srt";
                candidates = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                    .Where(path => string.Equals(Path.GetFileName(path), expectedName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else
            {
                var title = request.Title.Trim();
                if (title.Length == 0)
                {
                    return VideoAssetLookup.Failure("该视频缺少标题，无法定位本地文件。");
                }

                var videoDirectory = DownloadFileNaming.GetVideoDirectory(root, request.ExternalId);
                if (videoDirectory is null)
                {
                    return VideoAssetLookup.Failure("该视频缺少有效的平台 ID，无法定位本地文件。");
                }

                lookupRoot = videoDirectory;
                var inspection = DownloadOutputInspector.Inspect(root, title, request.ExternalId);
                candidates = inspection.CompletedFiles
                    .Where(path => request.Kind == VideoAssetKind.RawDescription
                        ? DownloadOutputInspection.IsDescriptionFile(path)
                        : DownloadOutputInspection.IsMediaFile(path))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VideoAssetLookup.Failure($"无法读取{rootLabel}：{ex.Message}");
        }

        return new VideoAssetLookup(lookupRoot, candidates, null);
    }

    private static bool IsSafeFileStem(string code) =>
        code.Length is > 0 and <= 2 &&
        code.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}

public sealed record VideoAssetLookup(
    string RootDirectory,
    IReadOnlyList<string> Candidates,
    string? ErrorMessage)
{
    public static VideoAssetLookup Failure(string errorMessage) => new(string.Empty, [], errorMessage);
}
