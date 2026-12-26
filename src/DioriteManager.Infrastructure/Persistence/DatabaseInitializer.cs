using DioriteManager.Application.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// Ensures the SQLite directory exists, applies pending EF Core migrations, and configures WAL mode.
/// </summary>
public sealed class DatabaseInitializer(
    IDbContextFactory<DioriteDbContext> contextFactory,
    DatabaseOptions options,
    IAppDataUpgradeService? dataUpgrader = null,
    ILogger<DatabaseInitializer>? logger = null)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        if (dataUpgrader is not null)
        {
            var upgrade = await dataUpgrader.EnsureCurrentAsync(cancellationToken).ConfigureAwait(false);
            logger?.LogInformation(
                "Application data version checked: {FromVersion} -> {ToVersion}.",
                upgrade.FromVersion,
                upgrade.ToVersion);
        }

        // WAL improves read/write concurrency while keeping SQLite's single-writer guarantee.
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout = 5000;", cancellationToken).ConfigureAwait(false);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", cancellationToken).ConfigureAwait(false);

        logger?.LogInformation("Database initialized at {DatabasePath} with WAL mode.", options.DatabasePath);
    }
}
