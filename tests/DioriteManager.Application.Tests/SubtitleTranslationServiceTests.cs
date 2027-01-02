using System.Text.Json;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Translation;
using DioriteManager.Core.Jobs;

namespace DioriteManager.Application.Tests;

public sealed class SubtitleTranslationServiceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"diorite-translation-service-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task TranslateAsync_WritesValidatedStagedSrtAndRedactsApiKeyFromLogs()
    {
        Directory.CreateDirectory(_root);
        var sourcePath = Path.Combine(_root, "source.srt");
        File.WriteAllText(sourcePath, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");
        const string secret = "test-secret-key";
        var executor = new FakeExecutor(request =>
        {
            var json = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["1"] = new
                {
                    start_time = 0,
                    end_time = 1000,
                    original_subtitle = "Hello",
                    translated_subtitle = "你好"
                }
            });
            File.WriteAllText(request.OutputJsonPath, json);
            return new VideoCaptionerExecutionResult(true, 0, string.Empty, string.Empty, TimeSpan.Zero, null);
        }, $"Authorization: Bearer {secret}");
        var service = new SubtitleTranslationService(executor);
        var lines = new List<ProcessOutputLine>();

        var result = await service.TranslateAsync(
            new SubtitleTranslationRequest(
                Guid.NewGuid(),
                sourcePath,
                Path.Combine(_root, "stage"),
                "VideoCaptioner.exe",
                "https://api.example.test/v1",
                secret,
                "test-model",
                20,
                4,
                null,
                "zh-Hans"),
            lines.Add);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.StagedOutputPath);
        var output = await File.ReadAllTextAsync(result.StagedOutputPath!);
        Assert.Contains("你好", output);
        Assert.Contains("00:00:00,000 --> 00:00:01,000", output);
        Assert.DoesNotContain(secret, output);
        Assert.Contains(lines, line => line.Text.Contains("Authorization: Bearer ***", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Text.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TranslateAsync_AppliesPostProcessingOnlyToTranslatedCues()
    {
        Directory.CreateDirectory(_root);
        var sourcePath = Path.Combine(_root, "source-post.srt");
        File.WriteAllText(
            sourcePath,
            "1\n00:00:00,000 --> 00:00:01,000\nHello...\n\n2\n00:00:02,000 --> 00:00:03,000\nFallback\n");
        var executor = new FakeExecutor(request =>
        {
            var json = Path.GetFileName(request.InputSrtPath) == "source.srt"
                ? JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["1"] = new
                    {
                        start_time = 0,
                        end_time = 1000,
                        original_subtitle = "Hello...",
                        translated_subtitle = "奧利弗，你好..."
                    },
                    ["2"] = new
                    {
                        start_time = 2000,
                        end_time = 3000,
                        original_subtitle = "Fallback",
                        translated_subtitle = " "
                    }
                })
                : JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["1"] = new
                    {
                        start_time = 2000,
                        end_time = 3000,
                        original_subtitle = "Fallback",
                        translated_subtitle = " "
                    }
                });
            File.WriteAllText(request.OutputJsonPath, json);
            return new VideoCaptionerExecutionResult(true, 0, string.Empty, string.Empty, TimeSpan.Zero, null);
        }, "log line");
        var service = new SubtitleTranslationService(executor);

        var result = await service.TranslateAsync(
            new SubtitleTranslationRequest(
                Guid.NewGuid(),
                sourcePath,
                Path.Combine(_root, "stage-post"),
                "VideoCaptioner.exe",
                "https://api.example.test/v1",
                "secret",
                "test-model",
                20,
                4,
                null,
                "zh-Hans",
                TranslationPostProcessingOptions.Default,
                [
                    new TextReplacementRule("奧利弗", "Oliver"),
                    new TextReplacementRule("你好", "您好")
                ]));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var output = await File.ReadAllTextAsync(result.StagedOutputPath!);
        Assert.Contains("Oliver 您好…", output);
        Assert.Contains("Fallback", output);
        Assert.DoesNotContain("Hello...", output);
        Assert.NotNull(result.Diagnostics);
        Assert.True(result.Diagnostics.TraditionalConversionChecked);
        Assert.Empty(result.Diagnostics.TraditionalConversions);
    }

    [Fact]
    public async Task TranslateAsync_CollectsTimecodeAndTraditionalCharacterDiagnostics()
    {
        Directory.CreateDirectory(_root);
        var sourcePath = Path.Combine(_root, "source-diagnostics.srt");
        File.WriteAllText(
            sourcePath,
            "1\n00:00:00,000 --> 00:00:01,000\nHello\n\n2\n00:00:02,000 --> 00:00:03,000\nWorld\n");
        var executor = new FakeExecutor(request =>
        {
            var json = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["1"] = new
                {
                    start_time = 0,
                    end_time = 1000,
                    original_subtitle = "Hello",
                    translated_subtitle = "軟體與計程車，測試。"
                },
                ["2"] = new
                {
                    start_time = 2100,
                    end_time = 3200,
                    original_subtitle = "World",
                    translated_subtitle = "漢語。"
                }
            });
            File.WriteAllText(request.OutputJsonPath, json);
            return new VideoCaptionerExecutionResult(true, 0, string.Empty, string.Empty, TimeSpan.Zero, null);
        }, "log line");
        var service = new SubtitleTranslationService(executor);

        var result = await service.TranslateAsync(
            new SubtitleTranslationRequest(
                Guid.NewGuid(),
                sourcePath,
                Path.Combine(_root, "stage-diagnostics"),
                "VideoCaptioner.exe",
                "https://api.example.test/v1",
                "secret",
                "test-model",
                20,
                4,
                null,
                "zh-Hans",
                TranslationPostProcessingOptions.Default,
                [new TextReplacementRule("測試", "測試OK")]));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.Diagnostics);
        Assert.Single(result.Diagnostics.TimecodeMismatches);
        var mismatch = result.Diagnostics.TimecodeMismatches[0];
        Assert.Equal(2, mismatch.CueIndex);
        Assert.Equal(TimeSpan.FromSeconds(2), mismatch.SourceStart);
        Assert.Equal(2100, mismatch.ReturnedStartMilliseconds);
        Assert.Equal(3200, mismatch.ReturnedEndMilliseconds);
        Assert.True(result.Diagnostics.TraditionalConversionChecked);
        var conversions = result.Diagnostics.TraditionalConversions.ToDictionary(item => item.From, item => item);
        Assert.Equal(new CharacterConversion("軟", "软", 1), conversions["軟"]);
        Assert.Equal(new CharacterConversion("體", "体", 1), conversions["體"]);
        Assert.Equal(new CharacterConversion("與", "与", 1), conversions["與"]);
        Assert.Equal(new CharacterConversion("計", "计", 1), conversions["計"]);
        Assert.Equal(new CharacterConversion("車", "车", 1), conversions["車"]);
        Assert.Equal(new CharacterConversion("漢", "汉", 1), conversions["漢"]);
        Assert.Equal(new CharacterConversion("語", "语", 1), conversions["語"]);
        Assert.Equal(new CharacterConversion("測", "测", 1), conversions["測"]);
        Assert.Equal(new CharacterConversion("試", "试", 1), conversions["試"]);
        Assert.DoesNotContain(conversions.Keys, key => key.Contains("OK", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class FakeExecutor(
        Func<VideoCaptionerExecutionRequest, VideoCaptionerExecutionResult> handler,
        string logLine) : IVideoCaptionerExecutor
    {
        public Task<VideoCaptionerExecutionResult> ExecuteAsync(
            VideoCaptionerExecutionRequest request,
            Action<ProcessOutputLine>? onOutputLine = null,
            CancellationToken cancellationToken = default)
        {
            onOutputLine?.Invoke(new ProcessOutputLine(ProcessOutputChannel.StandardError, logLine));
            return Task.FromResult(handler(request));
        }
    }
}
