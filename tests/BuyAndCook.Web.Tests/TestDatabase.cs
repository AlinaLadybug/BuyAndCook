using BuyAndCook.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Tests;

/// <summary>A throwaway SQLite file with the app's schema.</summary>
internal sealed class TestDatabase : IDbContextFactory<AppDbContext>, IDisposable
{
    public TestDatabase()
    {
        using var db = CreateDbContext();
        db.Database.EnsureCreated();
    }

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"buyandcook-{Guid.NewGuid():N}.db");

    public AppDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={Path}").Options);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(Path);
    }
}
