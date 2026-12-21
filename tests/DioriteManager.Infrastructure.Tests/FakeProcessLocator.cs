namespace DioriteManager.Infrastructure.Tests;

internal static class FakeProcessLocator
{
    public static string ExecutablePath { get; } = Resolve();

    private static string Resolve()
    {
        var outputDirectory = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var configuration = outputDirectory.Parent?.Name ?? "Debug";
        var directory = outputDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DioriteManager.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new DirectoryNotFoundException("Could not locate the repository root for the fake process.");
        }

        var executablePath = Path.Combine(
            directory.FullName,
            "tests",
            "DioriteManager.FakeProcess",
            "bin",
            configuration,
            "net10.0",
            "DioriteManager.FakeProcess.exe");
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("The fake process test helper has not been built.", executablePath);
        }

        return executablePath;
    }
}
