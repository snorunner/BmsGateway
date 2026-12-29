using BmsGateway.App.Options;
namespace BmsGateway.App.Extensions;

public static class SettingsExtensions
{
    public static void AddSettings(this IHostApplicationBuilder builder)
    {
        builder.Services
            .AddOptions<LoggingOptions>()
            .Bind(builder.Configuration.GetSection(LoggingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services
            .AddOptions<AzureOptions>()
            .Bind(builder.Configuration.GetSection(AzureOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services
            .AddOptions<CommunicationOptions>()
            .Bind(builder.Configuration.GetSection(CommunicationOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services
            .AddOptions<BmsOptions>()
            .Bind(builder.Configuration.GetSection(BmsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services
            .AddOptions<RecordingOptions>()
            .Bind(builder.Configuration.GetSection(RecordingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services
            .AddOptions<RuntimeOptions>()
            .Bind(builder.Configuration.GetSection(RuntimeOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}