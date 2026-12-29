using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BmsGateway.Transport.Tests;

/// <summary>
/// A pretend Veeder-Root console behind a serial device server. It only listens on 127.0.0.1.
/// The answers follow the examples in the manual and are not recordings of real devices.
/// </summary>
internal sealed class FakeConsole : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<string, NetworkStream, CancellationToken, Task> _respond;
    private readonly ConcurrentQueue<(string Text, long Time)> _commands = new();
    private int _openConnections;
    private int _mostConnections;

    /// <param name="respond">Gets each command without the start character, and writes the answer.</param>
    public FakeConsole(Func<string, NetworkStream, CancellationToken, Task> respond)
    {
        _respond = respond;
        _listener.Start();
        _ = AcceptAsync();
    }

    public IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;

    public IReadOnlyList<string> Commands => [.. _commands.Select(c => c.Text)];

    /// <summary>The highest number of connections that were open at the same time.</summary>
    public int MostConnections => Volatile.Read(ref _mostConnections);

    /// <summary>The time between each command and the one before it.</summary>
    public IEnumerable<TimeSpan> GetGaps()
    {
        var times = _commands.Select(c => c.Time).ToArray();
        return times.Zip(times.Skip(1), Stopwatch.GetElapsedTime);
    }

    /// <summary>
    /// A console that answers every command with a complete message. The answer repeats the function code, but
    /// not the security code before it. The connection stays open until the other side hangs up.
    /// </summary>
    public static FakeConsole Answering(Func<string, string> getData) => new(async (command, stream, ct) =>
    {
        await stream.WriteAsync(Message(command[^6..], getData(command[^6..])), ct);
        await Task.Delay(Timeout.Infinite, ct);
    });

    public static FakeConsole Silent() => new((_, _, ct) => Task.Delay(Timeout.Infinite, ct));

    public static FakeConsole HangingUp() => new((_, _, _) => Task.CompletedTask);

    public static byte[] UnknownCommand => Encoding.ASCII.GetBytes("\u00019999FF1B\u0003");

    /// <summary>A complete message in the computer format, with a date and time and a correct checksum.</summary>
    public static byte[] Message(string functionCode, string data)
    {
        var text = $"\u0001{functionCode}2603011200{data}&&";
        var checksum = -text.Sum(c => c) & 0xFFFF;
        return Encoding.ASCII.GetBytes($"{text}{checksum:X4}\u0003");
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                _ = HandleAsync(await _listener.AcceptTcpClientAsync(_cts.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        var open = Interlocked.Increment(ref _openConnections);
        if (open > _mostConnections)
            _mostConnections = open;

        try
        {
            var stream = client.GetStream();
            var buffer = new byte[128];
            var length = await stream.ReadAsync(buffer, _cts.Token);
            if (length == 0)
                return;

            var command = Encoding.ASCII.GetString(buffer, 1, length - 1);
            _commands.Enqueue((command, Stopwatch.GetTimestamp()));

            // Stops when the other side hangs up, like the connection of a real device.
            using var hungUp = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var answer = _respond(command, stream, hungUp.Token);
            await Task.WhenAny(answer, WaitForHangUpAsync(stream, _cts.Token));
            hungUp.Cancel();
            await answer;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
        }
        finally
        {
            Interlocked.Decrement(ref _openConnections);
        }
    }

    private static async Task WaitForHangUpAsync(NetworkStream stream, CancellationToken ct)
    {
        try
        {
            while (await stream.ReadAsync(new byte[16], ct) > 0) { }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Dispose();
    }
}
