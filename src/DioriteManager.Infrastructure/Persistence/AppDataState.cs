namespace DioriteManager.Infrastructure.Persistence;

public sealed class AppDataState
{
    public int Id { get; set; } = 1;

    public int DataVersion { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
