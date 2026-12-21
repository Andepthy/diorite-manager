using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Playlists;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// EF Core SQLite implementation of <see cref="IPlaylistRepository"/>.
/// Uses short-lived DbContexts created per operation.
/// </summary>
public sealed class PlaylistRepository(IDbContextFactory<DioriteDbContext> contextFactory) : IPlaylistRepository
{
    public async Task<IReadOnlyList<PlaylistSummary>> GetSummariesAsync(CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await dbContext.Playlists
            .AsNoTracking()
            .OrderBy(p => p.CreatedAtUtc)
            .Select(p => new PlaylistSummary(
                p.Id,
                p.Name,
                p.Items.Count,
                p.LastSyncedAtUtc,
                p.CreatedAtUtc,
                p.UpdatedAtUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows;
    }

    public async Task<Playlist?> GetByIdWithItemsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await dbContext.Playlists
            .AsNoTracking()
            .Include(p => p.Items.OrderBy(i => i.Position))
                .ThenInclude(i => i.Video)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> ExistsByNameAsync(
        string normalizedName,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lowered = normalizedName.ToLowerInvariant();
        var query = dbContext.Playlists.AsNoTracking();
        if (excludeId.HasValue)
        {
            query = query.Where(p => p.Id != excludeId.Value);
        }

        return await query
            .AnyAsync(p => p.Name.ToLower() == lowered, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddAsync(Playlist playlist, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        dbContext.Playlists.Add(playlist);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(Playlist playlist, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Playlists
            .FirstOrDefaultAsync(p => p.Id == playlist.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Playlist '{playlist.Id}' was not found.");

        existing.Name = playlist.Name;
        existing.SourceUrl = playlist.SourceUrl;
        existing.WorkingDirectory = playlist.WorkingDirectory;
        existing.SubtitleDirectory = playlist.SubtitleDirectory;
        existing.DescriptionTemplate = playlist.DescriptionTemplate;
        existing.TranslationPromptTemplate = playlist.TranslationPromptTemplate;
        existing.ThumbnailPath = playlist.ThumbnailPath;
        existing.UpdatedAtUtc = playlist.UpdatedAtUtc;
        existing.LastSyncedAtUtc = playlist.LastSyncedAtUtc;

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Deletes only database records; never removes files or folders on disk.
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Playlists
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            return false;
        }

        dbContext.Playlists.Remove(existing);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
