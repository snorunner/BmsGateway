using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BmsGateway.App.Extensions;
using BmsGateway.Storage.Recording;

namespace BmsGateway.App;

/// <summary>Searches the captured responses from the command line. Never starts polling.</summary>
internal static class CapturesCommand
{
    public const string Name = "captures";

    private const string Usage = """
        Usage: captures [options]
          --ip <ip>            Only this controller
          --command <text>     Only commands that contain this text
          --contains <text>    Only responses that contain this text
          --since <date>       Only responses seen since this local date or time, such as 2026-12-31
          --limit <number>     The number of responses, newest first (default 20)
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // Keeps XML readable.
    };

    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(string[] args, string dataFolder, TextWriter output, TextWriter error)
    {
        string? ip = null, command = null, contains = null;
        DateTime? since = null;
        var limit = 20;

        for (var i = 0; i < args.Length; i += 2)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            var isValid = value is not null;

            switch (args[i])
            {
                case "--ip": ip = value; break;
                case "--command": command = value; break;
                case "--contains": contains = value; break;
                case "--limit": isValid = int.TryParse(value, out limit) && limit > 0; break;
                case "--since":
                    isValid = DateTimeOffset.TryParse(
                        value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date);
                    since = date.UtcDateTime;
                    break;
                default: isValid = false; break;
            }

            if (!isValid)
            {
                await error.WriteLineAsync($"Invalid option: {args[i]} {value}\n{Usage}");
                return 1;
            }
        }

        var path = RecordingExtensions.GetCapturesPath(dataFolder);
        if (!File.Exists(path))
        {
            await error.WriteLineAsync($"Nothing has been captured: {Path.GetFullPath(path)} does not exist.");
            return 1;
        }

        var services = new ServiceCollection();
        services.AddRecordingStore(path, maxResponsesPerCommand: int.MaxValue); // Only used when saving.
        await using var provider = services.BuildServiceProvider();

        var found = await provider.GetRequiredService<RecordingStore>().SearchAsync(ip, command, contains, since, limit);
        await output.WriteLineAsync(new JsonArray([.. found.Select(ToJson)]).ToJsonString(JsonOptions));
        return 0;
    }

    private static JsonObject ToJson(RawExchange exchange) => new()
    {
        ["DeviceType"] = exchange.DeviceType,
        ["Ip"] = exchange.Ip,
        ["RawCommand"] = exchange.RawCommand,
        ["RawResponse"] = exchange.GetResponseText(),
        ["StatusCode"] = exchange.StatusCode,
        ["LastSeen"] = DateTime.SpecifyKind(exchange.LastSeen, DateTimeKind.Utc)
    };
}
