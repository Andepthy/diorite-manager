namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// Configuration options for the local SQLite database.
/// </summary>
public sealed class DatabaseOptions
{
    public string DatabasePath { get; set; } = GetDefaultDatabasePath();

    public static string GetDefaultAppDataDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "DioriteManager");
    }

    public static string GetDefaultDatabasePath()
    {
        return Path.Combine(GetDefaultAppDataDirectory(), "database", "diorite-manager.db");
    }
}
