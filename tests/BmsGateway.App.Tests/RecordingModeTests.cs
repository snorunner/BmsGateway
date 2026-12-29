using System.Text.Json.Nodes;
using BmsGateway.App.Extensions;
using BmsGateway.App.Workers;
using BmsGateway.Storage.Telemetry;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BmsGateway.App.Tests;

/// <summary>From the settings to what is sent, stored and uploaded. Only connects to 127.0.0.1.</summary>
public sealed class RecordingModeTests : IDisposable
{
    private const string Ip = "127.0.0.1";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bmsgateway-test-{Guid.NewGuid():N}");
    private readonly FakeConsole _console = FakeConsole.Answering(_ => "11");

    public RecordingModeTests() => Directory.CreateDirectory(_folder);

    private string LivePath => Path.Combine(_folder, "database.db");
    private string CapturesPath => Path.Combine(_folder, "Raw", "captures.db");
    private string ReplayPath => Path.Combine(_folder, "Raw", "replay.db");

    public void Dispose()
    {
        _console.Dispose();
        ClearPools();
        Directory.Delete(_folder, recursive: true);
    }

    // Pooled connections keep the files open.
    private void ClearPools()
    {
        foreach (var path in new[] { LivePath, CapturesPath, ReplayPath })
        {
            using var connection = new SqliteConnection($"Data Source={path}");
            SqliteConnection.ClearPool(connection);
        }
    }

    private IHost CreateHost(bool capture, bool replay)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Communication:RequestDelaySeconds"] = "1",
            ["Communication:RequestTimeoutSeconds"] = "15",
            ["Communication:RequestRetryCount"] = "1",
            ["Bms:Entries:0:Ip"] = Ip,
            ["Bms:Entries:0:BmsType"] = "VeederRootTls350",
            ["Bms:Entries:0:Port"] = _console.Endpoint.Port.ToString(),
            ["Bms:Entries:0:SecurityCode"] = "S3CRET",
            ["Recording:Capture"] = capture.ToString(),
            ["Recording:Replay"] = replay.ToString()
        });
        builder.AddSettings();
        builder.Services.AddSingleton<MetricsTracker>();
        builder.AddTransports();
        builder.AddTelemetry(_folder);

        return builder.Build();
    }

    /// <summary>Starts like Program.cs, but only reads the units instead of polling.</summary>
    private async Task<string?> ReadUnitsAsync(bool capture, bool replay)
    {
        using var host = CreateHost(capture, replay);
        host.Services.PrepareDatabases(_folder);

        await foreach (var command in host.Services.GetRequiredKeyedService<IBmsClient>(Ip).GetPollingSequenceAsync(default))
        {
            if (command.Name == nameof(VeederRootReport.Units))
                return (await command.Action(default))?.ToJsonString();
        }

        throw new InvalidOperationException("The units were not requested.");
    }

    [Fact]
    public async Task Nothing_is_captured_by_default()
    {
        Assert.Contains("US", await ReadUnitsAsync(capture: false, replay: false));

        Assert.True(File.Exists(LivePath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(CapturesPath)));
    }

    [Fact]
    public async Task Captured_responses_are_replayed_without_a_connection()
    {
        var live = await ReadUnitsAsync(capture: true, replay: false);
        Assert.Contains("US", live);
        Assert.Single(_console.Commands);

        Assert.Equal(live, await ReadUnitsAsync(capture: false, replay: true));
        Assert.Single(_console.Commands);
    }

    [Fact]
    public async Task With_both_a_command_is_sent_once_and_replayed_afterwards()
    {
        Assert.Contains("US", await ReadUnitsAsync(capture: true, replay: true));
        Assert.Single(_console.Commands);

        Assert.Contains("US", await ReadUnitsAsync(capture: true, replay: true));
        Assert.Single(_console.Commands);
    }

    [Fact]
    public async Task A_replay_only_fails_without_captures_and_never_connects()
    {
        using var host = CreateHost(capture: false, replay: true);

        var error = Assert.Throws<InvalidOperationException>(() => host.Services.PrepareDatabases(_folder));

        Assert.Contains("captures.db", error.Message);
        Assert.False(File.Exists(ReplayPath));

        // An unknown command is not sent either.
        await ReadUnitsAsync(capture: true, replay: false);
        var sent = _console.Commands.Count;
        using (var db = new SqliteConnection($"Data Source={CapturesPath}"))
        {
            db.Open();
            using var delete = db.CreateCommand();
            delete.CommandText = "DELETE FROM Exchanges";
            delete.ExecuteNonQuery();
        }

        Assert.Null(await ReadUnitsAsync(capture: false, replay: true));
        Assert.Equal(sent, _console.Commands.Count);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void A_replay_is_never_uploaded_or_mixed_with_live_telemetry(bool capture, bool replay, bool isLive)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Recording:Capture"] = capture.ToString(),
            ["Recording:Replay"] = replay.ToString()
        });
        builder.AddTelemetry(_folder);

        Assert.Equal(isLive, builder.Services.Any(s => s.ImplementationType == typeof(TelemetryWorker)));

        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        Assert.Equal(
            isLive ? LivePath : ReplayPath,
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetDbConnection().DataSource);
    }

    [Fact]
    public void Only_the_replay_database_is_emptied_at_startup()
    {
        foreach (var replay in new[] { false, true })
        {
            using (var host = CreateHost(capture: true, replay))
            {
                host.Services.PrepareDatabases(_folder);
                Store(host);
            }

            using (var host = CreateHost(capture: true, replay))
            {
                host.Services.PrepareDatabases(_folder);
                using var scope = host.Services.CreateScope();
                Assert.Equal(replay ? 0 : 1, scope.ServiceProvider.GetRequiredService<AppDbContext>().Telemetry.Count());
            }
        }

        static void Store(IHost host)
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Telemetry.Add(new TelemetryRecord
            {
                Ip = Ip, DeviceKey = "a", DataKey = "b", DataValue = "c", Source = "d", Timestamp = DateTime.UtcNow
            });
            db.SaveChanges();
        }
    }

    private async Task<(int ExitCode, string Output, string Error)> SearchAsync(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exitCode = await CapturesCommand.RunAsync(args, _folder, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Captures_can_be_searched_from_the_command_line()
    {
        await ReadUnitsAsync(capture: true, replay: false);

        var (exitCode, output, _) = await SearchAsync("--ip", Ip, "--command", "i505", "--contains", "11", "--since", "2026-01-01");

        Assert.Equal(0, exitCode);
        var capture = Assert.Single(JsonNode.Parse(output)!.AsArray())!;
        Assert.Equal("VeederRootTls350", (string?)capture["DeviceType"]);
        Assert.Equal(Ip, (string?)capture["Ip"]);
        Assert.Equal("i50500", (string?)capture["RawCommand"]);
        Assert.Contains("i50500", (string?)capture["RawResponse"]);
        Assert.DoesNotContain("S3CRET", output);

        Assert.Empty(JsonNode.Parse((await SearchAsync("--ip", "192.0.2.9")).Output)!.AsArray());
        Assert.Empty(JsonNode.Parse((await SearchAsync("--since", "2999-01-01")).Output)!.AsArray());
    }

    [Theory]
    [InlineData("--unknown", "1")]
    [InlineData("--ip")]
    [InlineData("--limit", "0")]
    [InlineData("--since", "yesterday")]
    public async Task An_invalid_search_is_explained(params string[] args)
    {
        var (exitCode, output, error) = await SearchAsync(args);

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.Contains(args[0], error);
        Assert.Contains("Usage", error);
    }

    [Fact]
    public async Task A_search_without_captures_creates_no_database()
    {
        var (exitCode, _, error) = await SearchAsync();

        Assert.Equal(1, exitCode);
        Assert.Contains("Nothing has been captured", error);
        Assert.False(File.Exists(CapturesPath));
    }
}
