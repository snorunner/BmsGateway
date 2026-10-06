using BmsGateway.Storage.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace BmsGateway.App.Extensions;

public static class DatabaseExtensions
{
    public static void AddAppDatabase(this IServiceCollection services, string dbPath)
    {
        var directory = Path.GetDirectoryName(dbPath);

        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite($"Data Source={dbPath}"));
    }

    public static void EnsureAppDatabaseCreated(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        db.Database.EnsureCreated();
    }
}
