using Microsoft.EntityFrameworkCore;
using BmsGateway.Cloud.Persistence.Sqlite;
using BmsGateway.Cloud.Abstractions;
namespace BmsGateway.App.Extensions;

public static class CloudServiceExtensions
{
    public static IServiceCollection AddCloudPersistence(this IServiceCollection services)
    {
        var dataDirectory = Path.Combine(
            AppContext.BaseDirectory,
            "Data");

        Directory.CreateDirectory(dataDirectory);

        var databasePath = Path.Combine(
            dataDirectory,
            "cloudpersistence");

        services.AddDbContext<CloudDbContext>(options => options.UseSqlite($"Data Source={databasePath}"));

        services.AddScoped<IDeviceProvisioningStore, SqliteDeviceProvisioningStore>();

        return services;
    }

    public static async Task InitializeCloudPersistenceAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();

        await db.Database.MigrateAsync();
    }
}
