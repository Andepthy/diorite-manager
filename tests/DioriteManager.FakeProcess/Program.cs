using System.Diagnostics;
using System.Text;
using System.Text.Json;

const string playlistFixture = """
{
  "_type": "playlist",
  "id": "PLFAKE",
  "title": "概念图验证列表",
  "thumbnails": [
    { "url": "http://127.0.0.1:61123/thumb.png" }
  ],
  "entries": [
    {
      "_type": "url",
      "id": "video-one",
      "title": "第一集：从第一棵树开始",
      "duration": 14574,
      "url": "https://www.youtube.com/watch?v=video-one"
    },
    {
      "_type": "url",
      "id": "video-two",
      "title": "第二集：超长标题用于检查表格的截断与提示 | Minecraft Hardcore",
      "duration": 14207,
      "url": "https://www.youtube.com/watch?v=video-two"
    },
    {
      "_type": "url",
      "id": "video-three",
      "title": "第三集：漏斗视界事件",
      "duration": 18379,
      "url": "https://www.youtube.com/watch?v=video-three"
    }
  ]
}
""";

const string formatFixture = """
{
  "title": "Fake format fixture",
  "formats": [
    { "format_id": "602", "ext": "mp4", "vcodec": "vp09.00.10.08", "acodec": "none", "height": 144, "fps": 13, "tbr": 78.5, "protocol": "m3u8_native" },
    { "format_id": "313", "ext": "webm", "vcodec": "vp9", "acodec": "none", "height": 2160, "fps": 25, "tbr": 13466, "filesize": 1610612736, "protocol": "https" },
    { "format_id": "401", "ext": "mp4", "vcodec": "av01.0.12M.08", "acodec": "none", "height": 2160, "fps": 25, "tbr": 9024, "protocol": "https" },
    { "format_id": "137", "ext": "mp4", "vcodec": "avc1.640028", "acodec": "none", "height": 1080, "fps": 25, "tbr": 3038, "protocol": "https" },
    { "format_id": "248", "ext": "webm", "vcodec": "vp9", "acodec": "none", "height": 1080, "fps": 25, "tbr": 1158, "protocol": "https" },
    { "format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "abr": 129.5, "asr": 44100, "filesize_approx": 132120576, "protocol": "https" },
    { "format_id": "251", "ext": "webm", "vcodec": "none", "acodec": "opus", "abr": 128.9, "asr": 48000, "protocol": "https" }
  ]
}
""";

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
if (args.Contains("--flat-playlist", StringComparer.Ordinal) &&
    args.Contains("--dump-single-json", StringComparer.Ordinal))
{
    Console.Out.Write(playlistFixture);
    return 0;
}

if (args.Contains("--skip-download", StringComparer.Ordinal) &&
    args.Contains("--dump-single-json", StringComparer.Ordinal))
{
    Console.Out.Write(formatFixture);
    return 0;
}

if (args.Contains("--progress", StringComparer.Ordinal))
{
    var downloadUrl = args[^1];
    var videoId = "fake-video";
    if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var downloadUri))
    {
        foreach (var pair in downloadUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith("v=", StringComparison.Ordinal))
            {
                videoId = Uri.UnescapeDataString(pair[2..]);
            }
        }
    }

    Console.Error.Write("\r\u001b[K[download]  20.0% of 1.00MiB at 1.00MiB/s ETA 00:40");
    Console.Error.Write("\r\u001b[K[download]  45.5% of 1.00MiB at 1.00MiB/s ETA 00:30");
    Console.Error.Flush();
    var delayMilliseconds = int.TryParse(
        Environment.GetEnvironmentVariable("DIORITE_FAKE_DOWNLOAD_DELAY_MS"),
        out var configuredDelay) && configuredDelay >= 0
        ? configuredDelay
        : videoId.StartsWith("video-", StringComparison.Ordinal) ? 1400 : 900;
    await Task.Delay(delayMilliseconds);
    Console.Error.Write("\r\u001b[K[download]  70.0% of 1.00MiB at 1.00MiB/s ETA 00:05");
    Console.Error.Write("\r\u001b[K[download] 100% of 1.00MiB in 00:01\n");
    Console.Error.Flush();

    var outputDirectory = Path.Combine(Environment.CurrentDirectory, videoId);
    Directory.CreateDirectory(outputDirectory);
    if (!args.Contains("--skip-download", StringComparer.Ordinal))
    {
        if (args.Contains("-k", StringComparer.Ordinal))
        {
            await File.WriteAllTextAsync(
                Path.Combine(outputDirectory, "Fixture.f137.mp4"),
                "simulated intermediate video stream");
            await File.WriteAllTextAsync(
                Path.Combine(outputDirectory, "Fixture.f140.m4a"),
                "simulated intermediate audio stream");
        }

        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "Fixture.mp4"),
            "simulated video output");
    }

    if (args.Contains("--write-thumbnail", StringComparer.Ordinal))
    {
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "Fixture.png"),
            "simulated thumbnail output");
    }

    if (args.Contains("--write-description", StringComparer.Ordinal))
    {
        await File.WriteAllTextAsync(
            Path.Combine(outputDirectory, "Fixture.description"),
            "simulated original description");
    }

    return 0;
}

if (args.Length == 0)
{
    Console.Error.WriteLine("A fake-process mode is required.");
    return 2;
}

try
{
    switch (args[0])
    {
        case "echoargs":
            Console.Out.WriteLine(JsonSerializer.Serialize(args.Skip(1).ToArray()));
            return 0;

        case "streams":
            var count = args.Length > 1 ? int.Parse(args[1]) : 1000;
            var stdoutTask = Task.Run(() =>
            {
                for (var index = 0; index < count; index++)
                {
                    Console.Out.WriteLine($"OUT {index:D5} {new string('o', 48)}");
                }
            });
            var stderrTask = Task.Run(() =>
            {
                for (var index = 0; index < count; index++)
                {
                    Console.Error.WriteLine($"ERR {index:D5} {new string('e', 48)}");
                }
            });
            await Task.WhenAll(stdoutTask, stderrTask);
            return 0;

        case "exit":
            var exitCode = args.Length > 1 ? int.Parse(args[1]) : 1;
            Console.Out.WriteLine("before exit");
            Console.Error.WriteLine("simulated stderr failure");
            return exitCode;

        case "sleep":
            await Task.Delay(args.Length > 1 ? int.Parse(args[1]) : 1000);
            return 0;

        case "spawn-child-sleep":
            var child = Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "sleep", "60000" }
            }) ?? throw new InvalidOperationException("Child process could not be started.");
            Console.Out.WriteLine(child.Id);
            Console.Out.Flush();
            await Task.Delay(60000);
            return 0;

        case "noisy":
            var length = args.Length > 1 ? int.Parse(args[1]) : 100000;
            Console.Out.Write(new string('x', length));
            return 0;

        case "carriage-return":
            Console.Out.Write("progress 10%\rprogress 50%\rprogress 100%\n");
            Console.Out.Write("line1\r\nline2\n");
            Console.Out.Write("tail 25%\rtail 75%\r");
            return 0;

        case "crash":
            throw new InvalidOperationException("simulated unhandled exception");

        default:
            Console.Error.WriteLine($"Unknown fake-process mode: {args[0]}");
            return 2;
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 99;
}
