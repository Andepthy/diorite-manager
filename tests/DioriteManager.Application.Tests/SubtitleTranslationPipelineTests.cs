using System.Text;
using System.Text.Json;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Subtitles;
using DioriteManager.Application.Translation;

namespace DioriteManager.Application.Tests;

public sealed class SubtitleTranslationPipelineTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"diorite-translation-pipeline-tests-{Guid.NewGuid():N}");

    public SubtitleTranslationPipelineTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public async Task TranslateAsync_PreservesSourceCuesAndUsesTranslatedText()
    {
        var sourcePath = WriteSource(
            new SubtitleCue(1, TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(1), "Hello"),
            new SubtitleCue(2, TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(2600), "World"));
        var original = await File.ReadAllTextAsync(sourcePath);
        var executor = new ScriptedExecutor((request, call, _) =>
        {
            WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
            {
                [1] = new(0, 1000, "你好", "Hello"),
                [2] = new(1500, 2600, "世界", "World")
            });
            return Task.FromResult(Success(request));
        });

        var result = await Pipeline(executor).TranslateAsync(Request(sourcePath));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Null(result.WarningMessage);
        Assert.Equal(0, result.RetriedBatchCount);
        Assert.Equal(0, result.FallbackCueCount);
        Assert.Equal(["你好", "世界"], result.Cues.Select(cue => cue.Text));
        Assert.Equal([1, 2], result.Cues.Select(cue => cue.Index));
        Assert.Equal(TimeSpan.FromSeconds(1), result.Cues[0].End);
        Assert.Equal(TimeSpan.FromMilliseconds(2600), result.Cues[1].End);
        Assert.Equal(original, await File.ReadAllTextAsync(sourcePath));
        Assert.Single(executor.Requests);
    }

    [Fact]
    public async Task TranslateAsync_ReworksOnlyEmptyOriginalBatchesOnceThenFallsBackToEnglish()
    {
        var cues = Enumerable.Range(1, 6)
            .Select(index => new SubtitleCue(
                index,
                TimeSpan.FromSeconds(index * 2),
                TimeSpan.FromSeconds(index * 2 + 1),
                $"Source {index}"))
            .ToArray();
        var sourcePath = WriteSource(cues);
        var executor = new ScriptedExecutor((request, call, _) =>
        {
            var input = SrtParser.Parse(File.ReadAllText(request.InputSrtPath)).Cues;
            if (call == 1)
            {
                WriteJson(request.OutputJsonPath, Enumerable.Range(1, 6).ToDictionary(
                    index => index,
                    index => new JsonSegment(
                        (long)cues[index - 1].Start.TotalMilliseconds,
                        (long)cues[index - 1].End.TotalMilliseconds,
                        index <= 4 ? $"译文 {index}" : "",
                        cues[index - 1].Text)));
            }
            else if (call == 2)
            {
                Assert.Single(input);
                Assert.Equal("Source 5", input[0].Text);
                Assert.Equal(1, input[0].Index);
                WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
                {
                    [1] = new(
                        (long)input[0].Start.TotalMilliseconds,
                        (long)input[0].End.TotalMilliseconds,
                        "返工后的第五条",
                        input[0].Text)
                });
            }
            else
            {
                Assert.Equal(3, call);
                Assert.Single(input);
                Assert.Equal("Source 6", input[0].Text);
                WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
                {
                    [1] = new(
                        (long)input[0].Start.TotalMilliseconds,
                        (long)input[0].End.TotalMilliseconds,
                        " ",
                        input[0].Text)
                });
            }

            return Task.FromResult(Success(request));
        });

        var result = await Pipeline(executor).TranslateAsync(Request(sourcePath) with { BatchSize = 5 });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(3, executor.Requests.Count);
        Assert.Equal(2, result.RetriedBatchCount);
        Assert.Equal(1, result.FallbackCueCount);
        Assert.Equal("返工后的第五条", result.Cues[4].Text);
        Assert.Equal("Source 6", result.Cues[5].Text);
        Assert.Equal("译文 4", result.Cues[3].Text);
        Assert.NotNull(result.WarningMessage);
        Assert.Contains("1 条字幕", result.WarningMessage);
        Assert.Contains("回退为英文原文", result.WarningMessage);
    }

    [Fact]
    public async Task TranslateAsync_RepairsTimecodeDifferencesFromSourceWithoutRework()
    {
        var cues = new[]
        {
            new SubtitleCue(1, TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(1), "One"),
            new SubtitleCue(2, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "Two")
        };
        var sourcePath = WriteSource(cues);
        var executor = new ScriptedExecutor((request, _, _) =>
        {
            WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
            {
                [1] = new(10, 999, "一", "One"),
                [2] = new(2100, 3100, "二", "Two")
            });
            return Task.FromResult(Success(request));
        });

        var result = await Pipeline(executor).TranslateAsync(Request(sourcePath));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Single(executor.Requests);
        Assert.Equal(0, result.RetriedBatchCount);
        Assert.Equal(2, result.RepairedTimecodeCount);
        Assert.Equal(cues[0].Start, result.Cues[0].Start);
        Assert.Equal(cues[0].End, result.Cues[0].End);
        Assert.Equal(cues[1].Start, result.Cues[1].Start);
        Assert.Equal(cues[1].End, result.Cues[1].End);
        Assert.NotNull(result.TimecodeMismatches);
        Assert.Collection(
            result.TimecodeMismatches,
            mismatch =>
            {
                Assert.Equal(1, mismatch.CueIndex);
                Assert.Equal(10, mismatch.ReturnedStartMilliseconds);
                Assert.Equal(999, mismatch.ReturnedEndMilliseconds);
            },
            mismatch =>
            {
                Assert.Equal(2, mismatch.CueIndex);
                Assert.Equal(2100, mismatch.ReturnedStartMilliseconds);
                Assert.Equal(3100, mismatch.ReturnedEndMilliseconds);
            });
        Assert.NotNull(result.WarningMessage);
        Assert.Contains("2 条字幕", result.WarningMessage);
        Assert.Contains("时间码", result.WarningMessage);
    }

    [Fact]
    public async Task TranslateAsync_ReportsExtraKeysAsWarningAndKeepsExpectedSegments()
    {
        var sourcePath = WriteSource(
            new SubtitleCue(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Hello"));
        var executor = new ScriptedExecutor((request, _, _) =>
        {
            WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
            {
                [1] = new(1000, 2000, "你好", "Hello"),
                [2] = new(3000, 4000, "多余", "Extra")
            });
            return Task.FromResult(Success(request));
        });

        var result = await Pipeline(executor).TranslateAsync(Request(sourcePath));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(3, Assert.Single(result.Cues).Index);
        Assert.Contains("额外", result.WarningMessage);
    }

    [Fact]
    public async Task TranslateAsync_AppliesPostProcessDelegateOnlyToTranslatedCues()
    {
        var sourcePath = WriteSource(
            new SubtitleCue(1, TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(1), "One"),
            new SubtitleCue(2, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "Two"));
        var executor = new ScriptedExecutor((request, call, _) =>
        {
            if (call == 1)
            {
                WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
                {
                    [1] = new(0, 1000, "一", "One"),
                    [2] = new(2000, 3000, " ", "Two")
                });
            }
            else
            {
                WriteJson(request.OutputJsonPath, new Dictionary<int, JsonSegment>
                {
                    [1] = new(2000, 3000, " ", "Two")
                });
            }

            return Task.FromResult(Success(request));
        });

        var result = await Pipeline(executor).TranslateAsync(
            Request(sourcePath),
            postProcessTranslation: text => $"[{text}]");

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("[一]", result.Cues[0].Text);
        Assert.Equal("Two", result.Cues[1].Text);
    }

    [Fact]
    public async Task TranslateAsync_FailsWhenInitialProcessFails()
    {
        var sourcePath = WriteSource(
            new SubtitleCue(1, TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(1), "Hello"));
        var executor = new ScriptedExecutor((_, _, _) => Task.FromResult(
            new VideoCaptionerExecutionResult(false, 5, string.Empty, "bad key", TimeSpan.Zero, "API 认证失败")));

        var result = await Pipeline(executor).TranslateAsync(Request(sourcePath));

        Assert.False(result.IsSuccess);
        Assert.Contains("API 认证失败", result.ErrorMessage);
        Assert.Equal(5, result.ExitCode);
        Assert.Empty(result.Cues);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private SubtitleTranslationPipeline Pipeline(IVideoCaptionerExecutor executor) => new(executor);

    private SubtitleTranslationRequest Request(string sourcePath) => new(
        Guid.NewGuid(),
        sourcePath,
        Path.Combine(_root, "stage"),
        "fake-video-captioner.exe",
        "https://api.example.test/v1",
        "test-api-key",
        "test-model",
        20,
        4,
        "Keep terminology consistent.",
        "zh-Hans");

    private string WriteSource(params SubtitleCue[] cues)
    {
        var path = Path.Combine(_root, $"source-{Guid.NewGuid():N}.srt");
        File.WriteAllText(path, SubtitleSrtWriter.Write(cues), new UTF8Encoding(false));
        return path;
    }

    private static VideoCaptionerExecutionResult Success(VideoCaptionerExecutionRequest request) =>
        new(true, 0, string.Empty, string.Empty, TimeSpan.FromMilliseconds(10), null);

    private static void WriteJson(string path, IReadOnlyDictionary<int, JsonSegment> segments)
    {
        var json = JsonSerializer.Serialize(
            segments.ToDictionary(
                pair => pair.Key.ToString(),
                pair => new
                {
                    start_time = pair.Value.Start,
                    end_time = pair.Value.End,
                    original_subtitle = pair.Value.Original,
                    translated_subtitle = pair.Value.Translated
                }),
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    private sealed record JsonSegment(long Start, long End, string Translated, string Original);

    private sealed class ScriptedExecutor(
        Func<VideoCaptionerExecutionRequest, int, CancellationToken, Task<VideoCaptionerExecutionResult>> handler)
        : IVideoCaptionerExecutor
    {
        public List<VideoCaptionerExecutionRequest> Requests { get; } = [];

        public Task<VideoCaptionerExecutionResult> ExecuteAsync(
            VideoCaptionerExecutionRequest request,
            Action<ProcessOutputLine>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return handler(request, Requests.Count, cancellationToken);
        }
    }
}
