using BmsGateway.App.Options;
namespace BmsGateway.App.Extensions;

public static class SettingsExtensions
{
    public static void AddSettings(this IHostApplicationBuilder builder)
    {
        builder.Services
            .AddOptions<LoggingOptions>()
            .Bind(builder.Configuration.GetSection(LoggingOptions.SectionName))
            .ValidateOnStart();
    }
}
