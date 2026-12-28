using DioriteManager.Core.Playlists;
using DioriteManager.Core.Jobs;
using DioriteManager.Core.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// EF Core database context for Diorite Manager's local SQLite store.
/// Always obtain short-lived instances via <see cref="IDbContextFactory{TContext}"/>.
/// </summary>
public sealed class DioriteDbContext(DbContextOptions<DioriteDbContext> options) : DbContext(options)
{
    public DbSet<Playlist> Playlists => Set<Playlist>();

    public DbSet<Video> Videos => Set<Video>();

    public DbSet<VideoChapter> VideoChapters => Set<VideoChapter>();

    public DbSet<PlaylistItem> PlaylistItems => Set<PlaylistItem>();

    public DbSet<DownloadJob> DownloadJobs => Set<DownloadJob>();

    public DbSet<JobStep> JobSteps => Set<JobStep>();

    public DbSet<AppDataState> AppDataStates => Set<AppDataState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var dateTimeOffsetConverter = new ValueConverter<DateTimeOffset, long>(
            v => v.UtcTicks,
            v => new DateTimeOffset(v, TimeSpan.Zero));

        var nullableDateTimeOffsetConverter = new ValueConverter<DateTimeOffset?, long?>(
            v => v.HasValue ? v.Value.UtcTicks : null,
            v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

        modelBuilder.Entity<Playlist>(entity =>
        {
            entity.ToTable("Playlists");
            entity.HasKey(p => p.Id);

            entity.Property(p => p.Name)
                .IsRequired()
                .HasMaxLength(PlaylistValidation.MaxNameLength);

            entity.Property(p => p.SourceUrl).HasMaxLength(PlaylistValidation.MaxUrlLength);
            entity.Property(p => p.WorkingDirectory).HasMaxLength(PlaylistValidation.MaxPathLength);
            entity.Property(p => p.SubtitleDirectory).HasMaxLength(PlaylistValidation.MaxPathLength);
            entity.Property(p => p.DescriptionTemplate).HasMaxLength(PlaylistValidation.MaxTemplateLength);
            entity.Property(p => p.TranslationPromptTemplate).HasMaxLength(PlaylistValidation.MaxTemplateLength);
            entity.Property(p => p.ThumbnailPath).HasMaxLength(PlaylistValidation.MaxPathLength);

            entity.Property(p => p.CreatedAtUtc).HasConversion(dateTimeOffsetConverter);
            entity.Property(p => p.UpdatedAtUtc).HasConversion(dateTimeOffsetConverter);
            entity.Property(p => p.LastSyncedAtUtc).HasConversion(nullableDateTimeOffsetConverter);

            entity.HasIndex(p => p.Name)
                .IsUnique()
                .HasDatabaseName("IX_Playlists_Name");
        });

        modelBuilder.Entity<Video>(entity =>
        {
            entity.ToTable("Videos");
            entity.HasKey(v => v.Id);

            entity.Property(v => v.Platform)
                .IsRequired()
                .HasMaxLength(64);

            entity.Property(v => v.ExternalId)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(v => v.Title)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(v => v.Url).HasMaxLength(PlaylistValidation.MaxUrlLength);
            entity.Property(v => v.ThumbnailUrl).HasMaxLength(PlaylistValidation.MaxUrlLength);
            entity.Property(v => v.MetadataUpdatedAtUtc).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(v => v.DetailsUpdatedAtUtc).HasConversion(nullableDateTimeOffsetConverter);

            entity.HasIndex(v => new { v.Platform, v.ExternalId })
                .IsUnique()
                .HasDatabaseName("IX_Videos_Platform_ExternalId");
        });

        modelBuilder.Entity<VideoChapter>(entity =>
        {
            entity.ToTable("VideoChapters");
            entity.HasKey(chapter => chapter.Id);
            entity.Property(chapter => chapter.Title).IsRequired().HasMaxLength(512);

            entity.HasOne<Video>()
                .WithMany(video => video.Chapters)
                .HasForeignKey(chapter => chapter.VideoId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(chapter => new { chapter.VideoId, chapter.Position })
                .HasDatabaseName("IX_VideoChapters_VideoId_Position");
        });

        modelBuilder.Entity<PlaylistItem>(entity =>
        {
            entity.ToTable("PlaylistItems");
            entity.HasKey(i => i.Id);

            entity.Property(i => i.Code)
                .IsRequired()
                .HasMaxLength(32);

            entity.Property(i => i.CustomPlaceholder).HasMaxLength(256);
            entity.Property(i => i.EtaText).HasMaxLength(64);
            entity.Property(i => i.AddedAtUtc).HasConversion(dateTimeOffsetConverter);

            entity.HasOne(i => i.Playlist)
                .WithMany(p => p.Items)
                .HasForeignKey(i => i.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(i => i.Video)
                .WithMany()
                .HasForeignKey(i => i.VideoId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(i => new { i.PlaylistId, i.VideoId })
                .IsUnique()
                .HasDatabaseName("IX_PlaylistItems_PlaylistId_VideoId");

            entity.HasIndex(i => new { i.PlaylistId, i.Position })
                .HasDatabaseName("IX_PlaylistItems_PlaylistId_Position");
        });

        modelBuilder.Entity<DownloadJob>(entity =>
        {
            entity.ToTable("DownloadJobs");
            entity.HasKey(j => j.Id);

            entity.Property(j => j.Status).HasConversion<int>();
            entity.Property(j => j.TranscriptionVadFilter).HasDefaultValue(false).IsRequired();
            entity.Property(j => j.TranscriptionUseBatched).HasDefaultValue(false).IsRequired();
            entity.Property(j => j.TranscriptionModel)
                .IsRequired()
                .HasMaxLength(TranscriptionJobOptions.MaxModelLength)
                .HasDefaultValue(TranscriptionJobOptions.DefaultModel);
            entity.Property(j => j.TranscriptionLanguage)
                .IsRequired()
                .HasMaxLength(TranscriptionJobOptions.MaxLanguageLength)
                .HasDefaultValue(TranscriptionJobOptions.DefaultLanguage);
            entity.Property(j => j.TranscriptionOutputPath).HasMaxLength(PlaylistValidation.MaxPathLength);
            entity.Property(j => j.TranslationProfileName).HasMaxLength(100);
            entity.Property(j => j.TranslationApiBase).HasMaxLength(2048);
            entity.Property(j => j.TranslationModel).HasMaxLength(256);
            entity.Property(j => j.TranslationTargetLanguage).HasMaxLength(32);
            entity.Property(j => j.TranslationPrompt).HasMaxLength(PlaylistValidation.MaxTemplateLength);
            entity.Property(j => j.TranslationCustomReplacementsEnabled).HasDefaultValue(false).IsRequired();
            entity.Property(j => j.TranslationSanitizeEnabled).HasDefaultValue(false).IsRequired();
            entity.Property(j => j.TranslationTraditionalToSimplifiedEnabled).HasDefaultValue(false).IsRequired();
            entity.Property(j => j.TranslationOutputPath).HasMaxLength(PlaylistValidation.MaxPathLength);
            entity.Property(j => j.EtaText).HasMaxLength(64);
            entity.Property(j => j.ErrorSummary).HasMaxLength(2048);
            entity.Property(j => j.LogPath).HasMaxLength(PlaylistValidation.MaxPathLength);
            entity.Property(j => j.RecoveryChecked).HasDefaultValue(false).IsRequired();

            entity.Property(j => j.CreatedAtUtc).HasConversion(dateTimeOffsetConverter);
            entity.Property(j => j.StartedAtUtc).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(j => j.FinishedAtUtc).HasConversion(nullableDateTimeOffsetConverter);

            entity.OwnsOne(j => j.Options, options =>
            {
                options.Property(o => o.VideoCodec).HasConversion<int>();
                options.Property(o => o.VideoQuality).HasConversion<int>();
                options.Property(o => o.AudioCodec).HasConversion<int>();
                options.Property(o => o.AudioQuality).HasConversion<int>();
                options.Property(o => o.VideoFormatId).HasMaxLength(128);
                options.Property(o => o.AudioFormatId).HasMaxLength(128);
                options.Property(o => o.KeepIntermediateFiles).HasDefaultValue(false).IsRequired();
            });

            entity.HasOne<PlaylistItem>()
                .WithMany()
                .HasForeignKey(j => j.PlaylistItemId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<Video>()
                .WithMany()
                .HasForeignKey(j => j.VideoId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(j => new { j.PlaylistId, j.CreatedAtUtc })
                .HasDatabaseName("IX_DownloadJobs_PlaylistId_CreatedAtUtc");

            entity.HasIndex(j => j.Status)
                .HasDatabaseName("IX_DownloadJobs_Status");
        });

        modelBuilder.Entity<JobStep>(entity =>
        {
            entity.ToTable("JobSteps");
            entity.HasKey(step => step.Id);

            entity.Property(step => step.StepType).HasConversion<int>();
            entity.Property(step => step.Status).HasConversion<int>();
            entity.Property(step => step.ToolName).IsRequired().HasMaxLength(64);
            entity.Property(step => step.ErrorSummary).HasMaxLength(2048);
            entity.Property(step => step.StartedAtUtc).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(step => step.FinishedAtUtc).HasConversion(nullableDateTimeOffsetConverter);

            entity.HasOne<DownloadJob>()
                .WithMany()
                .HasForeignKey(step => step.JobId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(step => new { step.JobId, step.Sequence })
                .IsUnique()
                .HasDatabaseName("IX_JobSteps_JobId_Sequence");
        });

        modelBuilder.Entity<AppDataState>(entity =>
        {
            entity.ToTable("AppDataStates");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).ValueGeneratedNever();
            entity.Property(state => state.DataVersion).IsRequired();
            entity.Property(state => state.UpdatedAtUtc).IsRequired();
        });

    }
}
