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

    private string SubtitleDirectory => Path.Combine(_root, "subtitles");

    public VideoAssetOpenServiceTests()
    {
        Directory.CreateDirectory(WorkingDirectory);
        Directory.CreateDirectory(SubtitleDirectory);
    }

    [Fact]
    public async Task OpenAsync_Video_OpensUniqueMediaMatchAndIgnoresSidecars()
    {
        var media = CreateFile(WorkingDirectory, "中文 标题 [AbC_123].mp4");
        CreateFile(WorkingDirectory, "中文 标题 [AbC_123].png");
        CreateFile(WorkingDirectory, "中文 标题 [AbC_123].description");
        CreateFile(WorkingDirectory, "中文 标题 [AbC_123].mp4.part");
        CreateFile(WorkingDirectory, "另一个视频 [other].mp4");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.Video));

        Assert.True(result.IsSuccess);
        Assert.Equal(media, Assert.Single(files.Opened));
        Assert.Empty(folders.Opened);
    }

    [Fact]
    public async Task OpenAsync_Video_OpensContainingDirectoryWhenSeveralCandidatesExist()
    {
        CreateFile(WorkingDirectory, "First [AbC_123].mp4");
        CreateFile(WorkingDirectory, "Second [AbC_123].webm");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.Video));

        Assert.True(result.IsSuccess);
        Assert.Empty(files.Opened);
        Assert.Equal(WorkingDirectory, Assert.Single(folders.Opened));
    }

    [Fact]
    public async Task OpenAsync_Description_OpensTheUniqueDescriptionFile()
    {
        CreateFile(WorkingDirectory, "标题 [AbC_123].mp4");
        var description = CreateFile(WorkingDirectory, "标题 [AbC_123].description");
        var files = new RecordingFileLauncher();
        var folders = new RecordingFolderLauncher();
        var service = new VideoAssetOpenService(files, folders);

        var result = await service.OpenAsync(Request(VideoAssetKind.RawDescription));

        Assert.True(result.IsSuccess);
        Assert.Equal(description, Assert.Single(files.Opened));
        Assert.Empty(folders.Opened);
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

        var englishResult = await service.OpenAsync(Request(VideoAssetKind.EnglishSubtitle));
        var chineseResult = await service.OpenAsync(Request(VideoAssetKind.ChineseSubtitle));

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

        var video = await service.OpenAsync(Request(VideoAssetKind.Video));
        var description = await service.OpenAsync(Request(VideoAssetKind.RawDescription));
        var english = await service.OpenAsync(Request(VideoAssetKind.EnglishSubtitle));
        var chinese = await service.OpenAsync(Request(VideoAssetKind.ChineseSubtitle));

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
            workingDirectory: null));
        var missingDirectory = await service.OpenAsync(Request(
            VideoAssetKind.EnglishSubtitle,
            subtitleDirectory: Path.Combine(_root, "missing")));
        var noSubtitleDirectory = await service.OpenAsync(Request(
            VideoAssetKind.ChineseSubtitle,
            subtitleDirectory: null));

        Assert.False(noDirectory.IsSuccess);
        Assert.Contains("尚未配置工作文件夹", noDirectory.ErrorMessage);
        Assert.False(missingDirectory.IsSuccess);
        Assert.Contains("字幕文件夹不存在", missingDirectory.ErrorMessage);
        Assert.False(noSubtitleDirectory.IsSuccess);
        Assert.Contains("尚未配置字幕文件夹", noSubtitleDirectory.ErrorMessage);
    }

    [Fact]
    public async Task OpenAsync_FileLauncherFailure_IsReturnedToCaller()
    {
        CreateFile(WorkingDirectory, "Title [AbC_123].mp4");
        var files = new RecordingFileLauncher
        {
            Result = (false, "没有可打开此文件的关联程序")
        };
        var service = new VideoAssetOpenService(files, new RecordingFolderLauncher());

        var result = await service.OpenAsync(Request(VideoAssetKind.Video));

        Assert.False(result.IsSuccess);
        Assert.Equal("没有可打开此文件的关联程序", result.ErrorMessage);
    }

    private VideoAssetOpenRequest Request(
        VideoAssetKind kind,
        string? workingDirectory = "__default__",
        string? subtitleDirectory = "__default__") =>
        new(
            kind,
            workingDirectory == "__default__" ? WorkingDirectory : workingDirectory,
            subtitleDirectory == "__default__" ? SubtitleDirectory : subtitleDirectory,
            "AbC_123",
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
