using System.Text;
using BmsGateway.Storage.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Storage.Tests;

public sealed class RecordingStoreTests : IDisposable
{
    private const string Ip = "192.0.2.1";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly TempRecording _recording;

    public RecordingStoreTests() => _recording = new TempRecording(maxResponsesPerCommand: 3, _time);

    public void Dispose() => _recording.Dispose();

    /// <summary>Saves a response, one minute after the previous one.</summary>
    private Task SaveAsync(
        string response, string command = "read", string ip = Ip, bool isUsable = true, string type = "Danfoss")
    {
        _time.Advance(TimeSpan.FromMinutes(1));

        return _recording.Store.SaveAsync(new RawExchange
        {
            DeviceType = type,
            Ip = ip,
            LookupKey = command,
            RawCommand = command,
            RawResponse = Encoding.UTF8.GetBytes(response),
            StatusCode = isUsable ? 200 : 500,
            IsUsable = isUsable
        });
    }

    private async Task<string?> FindAsync(string command = "read", bool orUnusable = false) =>
        (await _recording.Store.FindAsync("Danfoss", Ip, command, orUnusable))?.GetResponseText();

    private IEnumerable<string> Responses => _recording.GetAll().Select(e => e.GetResponseText());

    [Fact]
    public async Task The_newest_response_is_found()
    {
        await SaveAsync("old");
        await SaveAsync("new");

        Assert.Equal("new", await FindAsync());
    }

    [Fact]
    public async Task Another_command_ip_or_type_is_not_found()
    {
        await SaveAsync("a", command: "other");
        await SaveAsync("b", ip: "192.0.2.2");
        await SaveAsync("c", type: "EmersonE2");

        Assert.Null(await FindAsync(orUnusable: true));
    }

    [Fact]
    public async Task An_error_is_only_found_on_request_and_never_before_a_usable_response()
    {
        await SaveAsync("error", isUsable: false);
        Assert.Null(await FindAsync());
        Assert.Equal("error", await FindAsync(orUnusable: true));

        await SaveAsync("good");
        await SaveAsync("later error", isUsable: false);
        Assert.Equal("good", await FindAsync());
        Assert.Equal("good", await FindAsync(orUnusable: true));
    }

    [Fact]
    public async Task A_repeated_response_only_changes_the_time()
    {
        await SaveAsync("same");
        await SaveAsync("same");

        var exchange = Assert.Single(_recording.GetAll());
        Assert.Equal(TimeSpan.FromMinutes(1), exchange.LastSeen - exchange.FirstSeen);
    }

    [Fact]
    public async Task A_response_that_returns_later_is_the_newest_again()
    {
        await SaveAsync("a");
        await SaveAsync("b");
        await SaveAsync("a");

        Assert.Equal(["a", "b", "a"], Responses);
        Assert.Equal("a", await FindAsync());
    }

    [Fact]
    public async Task Only_the_newest_responses_to_each_command_are_kept()
    {
        await SaveAsync("other", command: "other");
        for (var i = 1; i <= 5; i++)
            await SaveAsync(i.ToString());

        Assert.Equal(["other", "3", "4", "5"], Responses);
    }

    [Fact]
    public async Task Errors_do_not_push_out_a_usable_response()
    {
        await SaveAsync("good");
        for (var i = 1; i <= 5; i++)
            await SaveAsync($"error {i}", isUsable: false);

        Assert.Equal(["good", "error 3", "error 4", "error 5"], Responses);
    }

    /// <summary>The database only sometimes fails when written to at the same time, so this looks at the writes.</summary>
    [Fact]
    public async Task Controllers_captured_at_the_same_time_are_saved_one_after_another()
    {
        var writes = new SlowWrites();
        _recording.Interceptors.Add(writes);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => _recording.Store.SaveAsync(new RawExchange
        {
            DeviceType = "Danfoss",
            Ip = $"192.0.2.{i % 10}",
            LookupKey = $"{i}",
            RawCommand = "read",
            RawResponse = [1]
        }))));

        Assert.Equal(20, _recording.GetAll().Count);
        Assert.Equal(1, writes.MostAtOnce);
    }

    /// <summary>Makes every write take long enough to overlap with others, if nothing prevents that.</summary>
    private sealed class SlowWrites : SaveChangesInterceptor
    {
        private readonly Lock _lock = new();
        private int _current;

        public int MostAtOnce { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                MostAtOnce = Math.Max(MostAtOnce, ++_current);

            await Task.Delay(20, cancellationToken);
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                _current--;

            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Every_search_filter_narrows_the_result()
    {
        await SaveAsync("<name>AC 1</name>", command: "read_hvac");
        await SaveAsync("<name>AC 1</name>", command: "read_hvac", ip: "192.0.2.2");
        await SaveAsync("<name>Pump</name>", command: "read_hvac");
        await SaveAsync("<name>AC 1</name>", command: "read_meters");
        var store = _recording.Store;

        Assert.Equal(4, (await store.SearchAsync()).Count);
        Assert.Equal(3, (await store.SearchAsync(ip: Ip)).Count);
        Assert.Equal(3, (await store.SearchAsync(command: "HVAC")).Count);
        Assert.Equal(3, (await store.SearchAsync(response: "ac 1")).Count);
        Assert.Equal(2, (await store.SearchAsync(sinceUtc: _time.GetUtcNow().UtcDateTime.AddMinutes(-1))).Count);
        Assert.Equal("read_meters", Assert.Single(await store.SearchAsync(limit: 1)).RawCommand);

        var match = Assert.Single(await store.SearchAsync(Ip, "hvac", "AC"));
        Assert.Equal("<name>AC 1</name>", match.GetResponseText());
    }

    [Theory]
    [InlineData("100%", "100%")]
    [InlineData("a_b", "a_b")]
    [InlineData(@"a\b", @"a\b")]
    [InlineData("it's", "it's")]
    public async Task Special_characters_are_searched_literally(string text, string search)
    {
        await SaveAsync("1000 axb a/b its", command: "1000 axb a/b its");
        await SaveAsync(text, command: text);

        Assert.Equal(text, Assert.Single(await _recording.Store.SearchAsync(response: search)).GetResponseText());
        Assert.Equal(text, Assert.Single(await _recording.Store.SearchAsync(command: search)).RawCommand);
    }

    [Fact]
    public async Task The_view_shows_responses_as_text()
    {
        await SaveAsync("<resp/>");
        _recording.Store.EnsureCreated(); // Runs at every start.

        using var db = _recording.CreateDbContext();
        Assert.Equal("<resp/>", db.Database.SqlQuery<string>($"SELECT RawResponse AS Value FROM Captures").Single());
    }
}
