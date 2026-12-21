using DioriteManager.Core.Abstractions;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure;

/// <summary>
/// Dependency injection registration helpers for infrastructure services.
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddDioriteInfrastructure(
        this IServiceCollection services,
        Action<DatabaseOptions>? configureDatabase = null)
    {
        var options = new DatabaseOptions();
        configureDatabase?.Invoke(options);

        services.AddSingleton(options);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = options.DatabasePath,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();

        services.AddDbContextFactory<DioriteDbContext>(builder =>
        {
            builder.UseSqlite(connectionString);
        });

        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<IPlaylistRepository, PlaylistRepository>();

        return services;
    }
}
