using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BmsGateway.Storage.Tests;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Clients;
using BmsGateway.Transport.Handlers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BmsGateway.Transport.Tests;

public sealed class BmsHandlerTests
{
    /// <summary>Otherwise commands would pile up for a controller that is slower than the polling cycle.</summary>
    [Fact]
    public async Task A_slow_controller_gets_one_command_at_a_time_and_no_new_ones_until_all_are_done()
    {
        var time = new FakeTimeProvider();
        using var database = new TempDatabase(time);
        var client = new SlowClient();
        var handler = new BmsHandler(
            "192.0.2.1", "Test", client, database.ScopeFactory, NullLogger<BmsHandler>.Instance, time);

        try
        {
            await AdvanceUntilAsync(() => client.Started == 1);
            await AdvanceAsync(cycles: 20);
            Assert.Equal((1, 1), (client.Sequences, client.Started));

            client.Finish(command: 0);
            await AdvanceUntilAsync(() => client.Started == 2);
            await AdvanceAsync(cycles: 20);
            Assert.Equal((1, 2), (client.Sequences, client.Started));

            client.Finish(command: 1);
            await AdvanceUntilAsync(() => client.Sequences == 2);
        }
        finally
        {
            handler.Stop();
            client.Finish(command: 0);
            client.Finish(command: 1);
            await handler.LoopTask.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // The handler looks for new commands every 5 seconds.
        async Task AdvanceAsync(int cycles)
        {
            for (var i = 0; i < cycles; i++)
            {
                time.Advance(TimeSpan.FromSeconds(5));
                await Task.Delay(5);
            }
        }

        async Task AdvanceUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 1000 && !condition(); i++)
                await AdvanceAsync(cycles: 1);

            Assert.True(condition(), "The handler is stuck.");
        }
    }

    /// <summary>Has two commands, which only finish when told to.</summary>
    private sealed class SlowClient : IBmsClient
    {
        private readonly TaskCompletionSource[] _commands =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)
        ];

        private int _sequences;
        private int _started;

        /// <summary>How often the handler asked for commands.</summary>
        public int Sequences => Volatile.Read(ref _sequences);

        public int Started => Volatile.Read(ref _started);

        public void Finish(int command) => _commands[command].TrySetResult();

        public async IAsyncEnumerable<ClientCommand> GetPollingSequenceAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            Interlocked.Increment(ref _sequences);

            foreach (var command in _commands)
            {
                yield return new ClientCommand("Test", async _ =>
                {
                    Interlocked.Increment(ref _started);
                    await command.Task;
                    return new JsonObject { ["data"] = new JsonArray() };
                });
            }
        }
    }
}
