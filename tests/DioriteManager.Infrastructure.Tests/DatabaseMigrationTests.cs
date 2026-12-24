using DioriteManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class DatabaseMigrationTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-migration-tests-{Guid.NewGuid():N}");

    private readonly ServiceProvider _provider;

    public DatabaseMigrationTests()
    {
        var databasePath = Path.Combine(_tempDirectory, "database", "diorite-manager.db");
        var services = new ServiceCollection();
        services.AddDioriteInfrastructure(options => options.DatabasePath = databasePath);
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task LatestMigration_RemovesTemplateLibraryAndAddsTranscriptionOptions()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var factory = _provider.GetRequiredService<IDbContextFactory<DioriteDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Templates';";
            Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync()));
        }

        var jobColumns = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info('DownloadJobs');";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                jobColumns.Add(reader.GetString(1));
            }
        }

        Assert.Contains("TranscriptionModel", jobColumns);
        Assert.Contains("TranscriptionLanguage", jobColumns);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }
}
