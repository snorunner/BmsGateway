using System.Diagnostics;
using System.Text;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Protocols;
using BmsGateway.Transport.Tcp;
using Polly;

namespace BmsGateway.Transport.Tests;

/// <summary>Real connections, but only to 127.0.0.1. Retries and the circuit breaker are tested with the app.</summary>
public sealed class TcpTransportTests
{
    private static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(300);

    private static readonly VeederRootProtocol Protocol = new();
    private static TcpRequest Request => Protocol.CreateRequest(VeederRootReport.TankLabels);

    private static TcpTransport Connect(FakeConsole console, TimeSpan timeout, int requestDelay = 0) =>
        new(console.Endpoint, timeout, requestDelay, breakDelay: 0, ResiliencePipeline<byte[]>.Empty);

    private static async Task AssertAnswerAsync(FakeConsole console, string expectedData)
    {
        await using var transport = Connect(console, LongTimeout);

        var result = await transport.SendAsync(Request);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(expectedData, VeederRootProtocol.GetData(result.Value!));
        Assert.Equal(TransportState.Ready, transport.CurrentState);
    }

    private static async Task AssertFailureAsync(FakeConsole console, string expectedReason)
    {
        await using var transport = Connect(console, ShortTimeout);

        var result = await transport.SendAsync(Request);

        Assert.False(result.IsSuccess);
        Assert.Contains(expectedReason, result.ErrorMessage);
        Assert.Equal(TransportState.Ready, transport.CurrentState);
    }

    [Fact]
    public async Task An_answer_in_one_piece_is_read()
    {
        using var console = FakeConsole.Answering(_ => "data");

        await AssertAnswerAsync(console, "data");
        Assert.Equal(["i60200"], console.Commands);
    }

    [Fact]
    public async Task An_answer_in_many_pieces_is_read()
    {
        using var console = new FakeConsole(async (command, stream, ct) =>
        {
            foreach (var part in FakeConsole.Message(command, "data").Chunk(5))
            {
                await stream.WriteAsync(part, ct);
                await Task.Delay(20, ct);
            }
        });

        await AssertAnswerAsync(console, "data");
    }

    /// <summary>Without this, every answer after a timeout would be taken for the answer to the next command.</summary>
    [Fact]
    public async Task The_rest_of_an_earlier_answer_is_skipped()
    {
        using var console = new FakeConsole(async (command, stream, ct) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("0000&&1234\u0003"), ct);
            await stream.WriteAsync(FakeConsole.Message("i20100", "late"), ct);
            await Task.Delay(20, ct);
            await stream.WriteAsync(FakeConsole.Message(command, "data"), ct);
        });

        await AssertAnswerAsync(console, "data");
    }

    [Fact]
    public async Task A_console_that_does_not_answer_is_a_failure()
    {
        using var console = FakeConsole.Silent();

        await AssertFailureAsync(console, "No complete answer");
    }

    [Fact]
    public async Task An_answer_with_a_wrong_checksum_is_a_failure()
    {
        using var console = new FakeConsole(async (command, stream, ct) =>
        {
            var message = FakeConsole.Message(command, "data");
            message[20]++;
            await stream.WriteAsync(message, ct);
            await Task.Delay(Timeout.Infinite, ct);
        });

        await AssertFailureAsync(console, "No complete answer");
    }

    [Fact]
    public async Task A_connection_that_closes_early_is_a_failure()
    {
        using var console = new FakeConsole(async (command, stream, ct) =>
            await stream.WriteAsync(FakeConsole.Message(command, "data").AsMemory(0, 12), ct));

        await AssertFailureAsync(console, "closed before the answer was complete");
    }

    [Fact]
    public async Task Endless_data_is_a_failure()
    {
        using var console = new FakeConsole(async (_, stream, ct) =>
        {
            while (true)
                await stream.WriteAsync(new byte[4096], ct);
        });
        await using var transport = Connect(console, LongTimeout);

        Assert.Contains("65536 bytes", (await transport.SendAsync(Request)).ErrorMessage);
    }

    [Fact]
    public async Task Commands_are_spaced_and_never_share_the_device()
    {
        using var console = FakeConsole.Answering(_ => "data");
        await using var transport = Connect(console, LongTimeout, requestDelay: 1);

        for (var i = 0; i < 3; i++)
            Assert.True((await transport.SendAsync(Request)).IsSuccess);

        Assert.Equal(1, console.MostConnections);
        Assert.All(console.GetGaps(), gap => Assert.True(gap >= TimeSpan.FromMilliseconds(950), $"Only {gap}."));
    }

    [Fact]
    public async Task There_is_also_a_pause_after_a_failure()
    {
        using var console = FakeConsole.HangingUp();
        await using var transport = Connect(console, LongTimeout, requestDelay: 1);
        var start = Stopwatch.GetTimestamp();

        Assert.False((await transport.SendAsync(Request)).IsSuccess);

        Assert.True(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(950));
    }

    [Fact]
    public async Task Cancelling_reaches_the_caller()
    {
        using var console = FakeConsole.Silent();
        await using var transport = Connect(console, LongTimeout);
        using var cts = new CancellationTokenSource(ShortTimeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendAsync(Request, cts.Token));
    }
}
