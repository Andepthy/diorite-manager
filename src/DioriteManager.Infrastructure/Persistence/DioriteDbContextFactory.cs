using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DioriteManager.Infrastructure.Persistence;

/// <summary>
/// Provides design-time creation of <see cref="DioriteDbContext"/> for EF Core migrations.
/// </summary>
public sealed class DioriteDbContextFactory : IDesignTimeDbContextFactory<DioriteDbContext>
{
    public DioriteDbContext CreateDbContext(string[] args)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabaseOptions.GetDefaultDatabasePath(),
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();

        var optionsBuilder = new DbContextOptionsBuilder<DioriteDbContext>();
        optionsBuilder.UseSqlite(connectionString);
        return new DioriteDbContext(optionsBuilder.Options);
    }
}
