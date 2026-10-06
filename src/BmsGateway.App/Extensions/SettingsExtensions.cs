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

        builder.Services
            .AddOptions<AzureOptions>()
            .Bind(builder.Configuration.GetSection(AzureOptions.SectionName))
            .ValidateOnStart();

        builder.Services
            .AddOptions<CommunicationOptions>()
            .Bind(builder.Configuration.GetSection(CommunicationOptions.SectionName))
            .ValidateOnStart();

        builder.Services
            .AddOptions<BmsOptions>()
            .Bind(builder.Configuration.GetSection(BmsOptions.SectionName))
            .ValidateOnStart();

        builder.Services
            .AddOptions<RuntimeOptions>()
            .Bind(builder.Configuration.GetSection(RuntimeOptions.SectionName))
            .ValidateOnStart();
    }
}