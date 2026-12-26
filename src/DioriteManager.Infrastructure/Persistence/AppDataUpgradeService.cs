using DioriteManager.Application.Data;
using Microsoft.EntityFrameworkCore;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// Dedicated persisted-data upgrade pipeline. It runs after EF schema migrations and
/// before any repository data is loaded. Breaking data changes belong in one ordered
/// case per version here instead of runtime compatibility branches in business code.
/// </summary>
public sealed class AppDataUpgradeService(IDbContextFactory<DioriteDbContext> contextFactory)
    : IAppDataUpgradeService
{
    public async Task<AppDataUpgradeResult> EnsureCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var state = await dbContext.AppDataStates
            .FirstOrDefaultAsync(candidate => candidate.Id == 1, cancellationToken)
            .ConfigureAwait(false);
        var fromVersion = state?.DataVersion ?? 0;
        if (fromVersion > AppDataVersion.Current)
        {
            throw new InvalidDataException(
                $"本地数据版本 {fromVersion} 高于当前应用支持的版本 {AppDataVersion.Current}，请升级应用。");
        }

        var version = fromVersion;
        while (version < AppDataVersion.Current)
        {
            version = version switch
            {
                0 => await UpgradeFrom0Async(dbContext, cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidDataException($"缺少从数据版本 {version} 升级的步骤。")
            };
        }

        if (state is null)
        {
            state = new AppDataState { Id = 1, DataVersion = version, UpdatedAtUtc = DateTimeOffset.UtcNow };
            dbContext.AppDataStates.Add(state);
        }
        else
        {
            state.DataVersion = version;
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new AppDataUpgradeResult(fromVersion, version);
    }

    private static Task<int> UpgradeFrom0Async(
        DioriteDbContext dbContext,
        CancellationToken cancellationToken)
    {
        // Version 0 was the unversioned format shipped before this ledger existed.
        // Its EF schema is already current when this method runs.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(1);
    }
}
