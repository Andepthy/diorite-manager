namespace DioriteManager.Application.Transcription;

public static class FasterWhisperExecutable
{
    public static string Resolve(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(expanded))
            {
                throw new InvalidOperationException("faster-whisper-xxl 路径必须是绝对路径，或留空以从 PATH 调用。");
            }

            if (!File.Exists(expanded))
            {
                throw new FileNotFoundException($"找不到 faster-whisper-xxl：{expanded}。请在“设置”中检查路径。");
            }

            return Path.GetFullPath(expanded);
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var rawDirectory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0)
            {
                continue;
            }

            foreach (var candidateName in new[] { "faster-whisper-xxl.exe", "faster-whisper-xxl" })
            {
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(directory, candidateName));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException(
            "未找到 faster-whisper-xxl。请在“设置”中填写 faster-whisper-xxl 路径，或确保它可在 PATH 中调用。");
    }
}
