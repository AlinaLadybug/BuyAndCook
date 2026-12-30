using System.Text.RegularExpressions;
using BuyAndCook.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace BuyAndCook.Web.Data;

/// <summary>PostgreSQL with migrations when a connection string is configured, otherwise a local SQLite file.</summary>
public static class DatabaseSetup
{
    public static string? PostgresConnectionString(IConfiguration configuration)
    {
        var value = configuration.GetConnectionString("Postgres") is { Length: > 0 } configured
            ? configured
            : configuration["DATABASE_URL"];
        return string.IsNullOrWhiteSpace(value) ? null : FromUri(value.Trim());
    }

    /// <summary>Npgsql does not read the postgresql:// form that hosting providers hand out.</summary>
    public static string FromUri(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var uri = new Uri(value);
        var user = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(user[0]),
            Password = user.Length > 1 ? Uri.UnescapeDataString(user[1]) : null
        };
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var option = Uri.UnescapeDataString(parts[1 % parts.Length]).Replace("-", "");
            switch (parts[0].ToLowerInvariant())
            {
                case "sslmode":
                    builder.SslMode = Enum.Parse<SslMode>(option, true);
                    break;
                case "channel_binding":
                    builder.ChannelBinding = Enum.Parse<ChannelBinding>(option, true);
                    break;
            }
        }

        return builder.ConnectionString;
    }

    public static void AddAppDatabase(this IServiceCollection services) =>
        services.AddDbContextFactory<AppDbContext>((provider, options) =>
        {
            if (PostgresConnectionString(provider.GetRequiredService<IConfiguration>()) is { } postgres)
            {
                options.UseNpgsql(postgres);
                return;
            }

            var path = provider.GetRequiredService<IDatabasePathProvider>().GetDatabasePath();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            options.UseSqlite($"Data Source={path}");
        });

    public static void InitializeDatabase(this IServiceProvider services)
    {
        using var db = services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
        if (db.Database.IsNpgsql())
        {
            db.Database.Migrate();
        }
        else
        {
            // EnsureCreated leaves an existing file as it is, so tables added since are created here.
            // It does not add columns to a table that is already there.
            if (!db.Database.EnsureCreated())
            {
                db.Database.ExecuteSqlRaw(Regex.Replace(db.Database.GenerateCreateScript(),
                    "CREATE (TABLE|INDEX|UNIQUE INDEX) ", "$0IF NOT EXISTS "));
            }
        }
    }
}

/// <summary>Used by `dotnet ef` only: migrations are PostgreSQL migrations.</summary>
public sealed class MigrationsContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=buyandcook").Options);
}
