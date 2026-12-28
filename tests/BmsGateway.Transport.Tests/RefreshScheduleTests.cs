using System.Text.Json.Nodes;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Handlers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Transport.Tests;

public sealed class RefreshScheduleTests
{
    private readonly FakeTimeProvider _time = new();

    private void AssertDueAfter(RefreshSchedule schedule, int minutes)
    {
        _time.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
        Assert.False(schedule.IsDue);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public void Retries_become_less_frequent_up_to_the_interval_and_start_over_after_a_success()
    {
        var schedule = new RefreshSchedule(TimeSpan.FromHours(2), _time);
        Assert.True(schedule.IsDue);

        foreach (var minutes in new[] { 10, 20, 40, 80, 120, 120 })
        {
            schedule.Record(stored: false);
            AssertDueAfter(schedule, minutes);
        }

        schedule.Record(stored: true);
        AssertDueAfter(schedule, 120);

        schedule.Record(stored: false);
        AssertDueAfter(schedule, 10);
    }

    [Fact]
    public void A_list_waits_while_the_one_it_requires_is_failing()
    {
        var required = new RefreshSchedule(TimeSpan.FromHours(2), _time);
        var schedule = new RefreshSchedule(TimeSpan.FromHours(2), _time, required);
        Assert.True(schedule.IsDue);

        required.Record(stored: false);
        Assert.False(schedule.IsDue);

        required.Record(stored: true);
        Assert.True(schedule.IsDue);
    }

    [Theory]
    [InlineData("""{ "data": [{ "device_key": "a", "data": { "value": "1" } }] }""", true)]
    [InlineData("""{ "data": [] }""", true)] // For example, a site without relays.
    [InlineData("""{ "data": [{ "device_key": "a" }] }""", false)]
    [InlineData("{}", false)]
    [InlineData(null, false)]
    [InlineData("throw", false)]
    public async Task A_command_is_told_whether_its_answer_was_stored(string? answer, bool expected)
    {
        using var database = new TempDatabase(_time);
        var completed = new TaskCompletionSource<bool>();
        var command = new ClientCommand(
            "Test",
            _ => answer == "throw"
                ? throw new InvalidOperationException("Test.")
                : Task.FromResult(answer is null ? null : JsonNode.Parse(answer)),
            stored => completed.TrySetResult(stored));

        var handler = new BmsHandler(
            "192.0.2.1", "Test", new SingleCommandClient(command), database.ScopeFactory,
            NullLogger<BmsHandler>.Instance, _time);

        Assert.Equal(expected, await completed.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        handler.Stop();
        await handler.LoopTask;
    }

    private sealed class SingleCommandClient(ClientCommand command) : IBmsClient
    {
        public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield return command;
        }
    }
}
