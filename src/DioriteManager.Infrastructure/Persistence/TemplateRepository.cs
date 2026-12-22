using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Templates;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Persistence;

public sealed class TemplateRepository(IDbContextFactory<DioriteDbContext> contextFactory) : ITemplateRepository
{
    public async Task<IReadOnlyList<Template>> GetAllAsync(
        TemplateKind? kind = null,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = dbContext.Templates.AsNoTracking();
        if (kind.HasValue)
        {
            query = query.Where(template => template.Kind == kind.Value);
        }

        return await query
            .OrderBy(template => template.Kind)
            .ThenBy(template => template.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<Template?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await dbContext.Templates
            .AsNoTracking()
            .FirstOrDefaultAsync(template => template.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> ExistsByNameAsync(
        TemplateKind kind,
        string normalizedName,
        Guid? excludeId = null,
        CancellationToken cancellationToken = default)
    {
        var lowered = normalizedName.ToLowerInvariant();
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = dbContext.Templates.AsNoTracking().Where(template => template.Kind == kind);
        if (excludeId.HasValue)
        {
            query = query.Where(template => template.Id != excludeId.Value);
        }

        return await query
            .AnyAsync(template => template.Name.ToLower() == lowered, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddAsync(Template template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        dbContext.Templates.Add(template);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAsync(Template template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Templates
            .FirstOrDefaultAsync(candidate => candidate.Id == template.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        existing.Name = template.Name;
        existing.Content = template.Content;
        existing.UpdatedAtUtc = template.UpdatedAtUtc;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await dbContext.Templates
            .FirstOrDefaultAsync(template => template.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        dbContext.Templates.Remove(existing);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
