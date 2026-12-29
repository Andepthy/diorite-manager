using DioriteManager.Application.Backups;
using DioriteManager.Core.Abstractions;
using DioriteManager.Application.Downloads;
using DioriteManager.Application.Data;
using DioriteManager.Application.Jobs;
using DioriteManager.Application.Processes;
using DioriteManager.Application.Settings;
using DioriteManager.Application.Synchronization;
using DioriteManager.Application.Thumbnails;
using DioriteManager.Application.Transcription;
using DioriteManager.Application.TextProcessing;
using DioriteManager.Application.Translation;
using DioriteManager.Infrastructure.Processes;
using DioriteManager.Infrastructure.Backups;
using DioriteManager.Infrastructure.Downloads;
using DioriteManager.Infrastructure.Llm;
using DioriteManager.Infrastructure.Logging;
using DioriteManager.Infrastructure.Persistence;
using DioriteManager.Infrastructure.Settings;
using DioriteManager.Infrastructure.Thumbnails;
using DioriteManager.Infrastructure.Tools;
using DioriteManager.Infrastructure.Transcription;
using DioriteManager.Infrastructure.Translation;
using DioriteManager.Infrastructure.TextProcessing;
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

        var databaseDirectory = Path.GetDirectoryName(options.DatabasePath);
        var appDataDirectory = databaseDirectory is null
            ? null
            : Directory.GetParent(databaseDirectory)?.FullName;
        appDataDirectory ??= DatabaseOptions.GetDefaultAppDataDirectory();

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
        services.AddSingleton<IAppDataUpgradeService, AppDataUpgradeService>();
        services.AddSingleton<IPlaylistRepository, PlaylistRepository>();
        services.AddSingleton<IJobRepository, JobRepository>();
        services.AddSingleton<IAppBackupService, FileAppBackupService>();
        services.AddSingleton<IAppSettingsService>(_ =>
            new JsonAppSettingsService(Path.Combine(appDataDirectory, "appsettings.json")));
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<YtDlpAdapter>();
        services.AddSingleton<IYtDlpAdapter>(provider => provider.GetRequiredService<YtDlpAdapter>());
        services.AddSingleton<IYtDlpFormatProbe>(provider => provider.GetRequiredService<YtDlpAdapter>());
        services.AddSingleton<IYtDlpVideoMetadataProbe>(provider => provider.GetRequiredService<YtDlpAdapter>());
        services.AddSingleton<IYtDlpDownloader, YtDlpDownloader>();
        services.AddSingleton<IFasterWhisperTranscriber, FasterWhisperAdapter>();
        services.AddSingleton<IVideoCaptionerExecutor, VideoCaptionerExecutor>();
        services.AddSingleton<ITraditionalToSimplifiedConverter, OpenCcTraditionalToSimplifiedConverter>();
        services.AddSingleton<ITextFileProcessingService, TextFileProcessingService>();
        services.AddSingleton<ISubtitleTranslationService, SubtitleTranslationService>();
        services.AddSingleton<ILlmConnectionChecker>(_ =>
            new OpenAiCompatibleLlmConnectionChecker(
                new HttpClient { Timeout = TimeSpan.FromSeconds(20) }));
        services.AddSingleton<IJobLogWriter>(_ => new FileJobLogWriter(appDataDirectory));
        services.AddSingleton<IJobLogReader, FileJobLogReader>();
        services.AddSingleton<IThumbnailDownloader>(_ =>
            new HttpThumbnailDownloader(
                new HttpClient { Timeout = TimeSpan.FromSeconds(20) },
                Path.Combine(appDataDirectory, "cache", "thumbnails")));

        return services;
    }
}
