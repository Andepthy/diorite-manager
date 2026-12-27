namespace DioriteManager.Application.Translation;

public static class VideoCaptionerExecutable
{
    private static readonly string[] CandidateNames =
    [
        "VideoCaptioner.exe",
        "videocaptioner.exe",
        "VideoCaptioner",
        "videocaptioner"
    ];

    public static string Resolve(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(expanded))
            {
                throw new InvalidOperationException("VideoCaptioner 路径必须是绝对路径，或留空以从 PATH 调用。");
            }

            if (!File.Exists(expanded))
            {
                throw new FileNotFoundException($"找不到 VideoCaptioner：{expanded}。请在“设置”中检查路径。");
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

            foreach (var candidateName in CandidateNames)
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
            "未找到 VideoCaptioner。请在“设置”中填写 VideoCaptioner 路径，或确保它可在 PATH 中调用。");
    }
}
