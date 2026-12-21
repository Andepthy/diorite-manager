using DioriteManager.Core.Playlists;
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

    public DbSet<PlaylistItem> PlaylistItems => Set<PlaylistItem>();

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

            entity.HasIndex(v => new { v.Platform, v.ExternalId })
                .IsUnique()
                .HasDatabaseName("IX_Videos_Platform_ExternalId");
        });

        modelBuilder.Entity<PlaylistItem>(entity =>
        {
            entity.ToTable("PlaylistItems");
            entity.HasKey(i => i.Id);

            entity.Property(i => i.Code)
                .IsRequired()
                .HasMaxLength(32);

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
    }
}
