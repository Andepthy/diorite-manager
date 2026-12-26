using DioriteManager.Application.Abstractions;
using DioriteManager.Application.Playlists;

namespace DioriteManager.Application.Tests;

public sealed class VideoAssetOpenServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "DioriteManager.Tests",
        Guid.NewGuid().ToString("N"));

    private string WorkingDirectory => Path.Combine(_root, "work");

    private string VideoDirectory => Path.Combine(WorkingDirectory, "AbC_123");

    private string SubtitleDirectory => Path.Combine(_root, "subtitles");

    public VideoAssetOpenServiceTests()
    {
        Directory.CreateDirectory(WorkingDirectory);
        Directory.CreateDirectory(SubtitleDirectory);
    }

    [Fact]
    public async Task OpenAsync_Video_OpensUniqueTitleMatchAndIgnoresSidecarsAndIntermediates()
    {
        var media = CreateFile(VideoDirectory, "中文 标题.mp4");
        CreateFile(VideoDirectory, "中文 标题.png");
        CreateFile(VideoDirectory, "中文 标题.description");
        CreateFile(VideoDirectory, "中文 标题.mp4.part");
        CreateFile(VideoDirectory, "中文 标题.f137.mp4");
        CreateFile(VideoDirectory, "另一个视频.mp4");
        CreateFile(WorkingDirectory, "中文 标题 [AbC_123].mp4");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "中文 标题"));

        Assert.True(result.IsSuccess);
        Assert.Equal(media, Assert.Single(files.Opened));
        Assert.Empty(folders.Opened);
    }

    [Fact]
    public async Task OpenAsync_Video_OpensContainingDirectoryWhenSeveralCandidatesExist()
    {
        CreateFile(VideoDirectory, "标题.mp4");
        CreateFile(VideoDirectory, "标题.webm");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "标题"));

        Assert.True(result.IsSuccess);
        Assert.Empty(files.Opened);
        Assert.Equal(VideoDirectory, Assert.Single(folders.Opened));
    }

    [Fact]
    public async Task OpenAsync_Description_OpensTheUniqueDescriptionFile()
    {
        CreateFile(VideoDirectory, "标题.mp4");
        var description = CreateFile(VideoDirectory, "标题.description");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.RawDescription, "标题"));

        Assert.True(result.IsSuccess);
        Assert.Equal(description, Assert.Single(files.Opened));
        Assert.Empty(folders.Opened);
    }

    [Fact]
    public async Task OpenAsync_Video_MatchesYtDlpWindowsSanitizedTitle()
    {
        var media = CreateFile(VideoDirectory, "Test：A ⧸ B？ ＂C＂ ＜D＞ ＊E＊ ｜F｜.mp4");
        var files = new RecordingFileLauncher();
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "Test：A / B? \"C\" <D> *E* |F|"));

        Assert.True(result.IsSuccess);
        Assert.Equal(media, Assert.Single(files.Opened));
    }

    [Fact]
    public async Task OpenAsync_Video_IgnoresOldRootTitleAndLegacyIdTaggedFiles()
    {
        CreateFile(WorkingDirectory, "旧视频 [AbC_123].mp4");
        CreateFile(WorkingDirectory, "旧视频.description");
        CreateFile(WorkingDirectory, "旧视频.mp4");
        var files = new RecordingFileLauncher();
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "旧视频"));

        Assert.False(result.IsSuccess);
        Assert.Contains("未找到", result.ErrorMessage);
        Assert.Empty(files.Opened);
    }

    [Fact]
    public async Task OpenAsync_Video_OpensCurrentVideoDirectoryInsteadOfLegacyRootFile()
    {
        var current = CreateFile(VideoDirectory, "新视频.mp4");
        CreateFile(WorkingDirectory, "新视频 [AbC_123].mp4");
        CreateFile(WorkingDirectory, "新视频.mp4");
        var files = new RecordingFileLauncher();
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "新视频"));

        Assert.True(result.IsSuccess);
        Assert.Equal(current, Assert.Single(files.Opened));
    }

    [Fact]
    public async Task OpenAsync_Subtitles_UseFixedCodeBasedNamesInSubtitleDirectoryRoot()
    {
        var english = CreateFile(SubtitleDirectory, "01.srt");
        var chinese = CreateFile(SubtitleDirectory, "01-zh.srt");
        CreateFile(SubtitleDirectory, "01-en.srt");
        CreateFile(SubtitleDirectory, "1.srt");
        CreateFile(Path.Combine(SubtitleDirectory, "nested"), "01.srt");
        var files = new RecordingFileLauncher();
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var englishResult = await service.OpenAsync(Request(VideoAssetKind.EnglishSubtitle, "标题"));
        var chineseResult = await service.OpenAsync(Request(VideoAssetKind.ChineseSubtitle, "标题"));

        Assert.True(englishResult.IsSuccess);
        Assert.True(chineseResult.IsSuccess);
        Assert.Equal([english, chinese], files.Opened);
    }

    [Fact]
    public async Task OpenAsync_MissingFile_ReportsShortMessageWithoutLaunchingAnything()
    {
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var video = await service.OpenAsync(Request(VideoAssetKind.Video, "标题"));
        var description = await service.OpenAsync(Request(VideoAssetKind.RawDescription, "标题"));
        var english = await service.OpenAsync(Request(VideoAssetKind.EnglishSubtitle, "标题"));
        var chinese = await service.OpenAsync(Request(VideoAssetKind.ChineseSubtitle, "标题"));

        Assert.False(video.IsSuccess);
        Assert.Contains("未找到", video.ErrorMessage);
        Assert.False(description.IsSuccess);
        Assert.Contains("未找到", description.ErrorMessage);
        Assert.False(english.IsSuccess);
        Assert.Contains("未找到", english.ErrorMessage);
        Assert.False(chinese.IsSuccess);
        Assert.Contains("未找到", chinese.ErrorMessage);
        Assert.Empty(files.Opened);
        Assert.Empty(folders.Opened);
    }

    [Fact]
    public async Task OpenAsync_UnconfiguredOrMissingDirectory_ReportsTheRelevantProblem()
    {
        var service = new VideoAssetOpenService(
            new RecordingFileLauncher(),
            new RecordingFolderLauncher());

        var noDirectory = await service.OpenAsync(Request(
            VideoAssetKind.Video,
            "标题",
            workingDirectory: null));
        var missingDirectory = await service.OpenAsync(Request(
            VideoAssetKind.EnglishSubtitle,
            "标题",
            subtitleDirectory: Path.Combine(_root, "missing")));
        var noSubtitleDirectory = await service.OpenAsync(Request(
            VideoAssetKind.ChineseSubtitle,
            "标题",
            subtitleDirectory: null));

        Assert.False(noDirectory.IsSuccess);
        Assert.Contains("尚未配置工作文件夹", noDirectory.ErrorMessage);
        Assert.False(missingDirectory.IsSuccess);
        Assert.Contains("字幕文件夹不存在", missingDirectory.ErrorMessage);
        Assert.False(noSubtitleDirectory.IsSuccess);
        Assert.Contains("尚未配置字幕文件夹", noSubtitleDirectory.ErrorMessage);
    }

    [Fact]
    public async Task OpenAsync_BlankTitle_ReportsMissingTitle()
    {
        var service = new VideoAssetOpenService(
            new RecordingFileLauncher(),
            new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "   "));

        Assert.False(result.IsSuccess);
        Assert.Contains("缺少标题", result.ErrorMessage);
    }

    [Fact]
    public async Task OpenAsync_FileLauncherFailure_IsReturnedToCaller()
    {
        CreateFile(VideoDirectory, "Title.mp4");
        var files = new RecordingFileLauncher
        {
            Result = (false, "没有可打开此文件的关联程序")
        };
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video, "Title"));

        Assert.False(result.IsSuccess);
        Assert.Equal("没有可打开此文件的关联程序", result.ErrorMessage);
    }

    private VideoAssetOpenRequest Request(
        VideoAssetKind kind,
        string title,
        string? workingDirectory = "__default__",
        string? subtitleDirectory = "__default__",
        string externalId = "AbC_123") =>
        new(
            kind,
            workingDirectory == "__default__" ? WorkingDirectory : workingDirectory,
            subtitleDirectory == "__default__" ? SubtitleDirectory : subtitleDirectory,
            externalId,
            title,
            "01");

    private static string CreateFile(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "fixture");
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class RecordingFileLauncher : IFileLauncher
    {
        public List<string> Opened { get; } = [];

        public (bool Success, string? ErrorMessage) Result { get; init; } = (true, null);

        public Task<(bool Success, string? ErrorMessage)> OpenFileAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingFolderLauncher : IFolderLauncher
    {
        public List<string> Opened { get; } = [];

        public Task<(bool Success, string? ErrorMessage)> OpenFolderAsync(
            string path,
            CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            return Task.FromResult<(bool, string?)>((true, null));
        }
    }
}
