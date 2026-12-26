namespace DioriteManager.Application.Data;

/// <summary>
/// Versions of persisted application data. Bump this for a breaking data-format change
/// and add the corresponding upgrade to <c>AppDataUpgradeService</c>.
/// </summary>
public static class AppDataVersion
{
    public const int Current = 1;
    public const int BackupFormatVersion = 1;
}

public sealed record AppDataUpgradeResult(int FromVersion, int ToVersion);

public interface IAppDataUpgradeService
{
    Task<AppDataUpgradeResult> EnsureCurrentAsync(CancellationToken cancellationToken = default);
}
