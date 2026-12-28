using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace BmsGateway.App.Tests;

/// <summary>
/// Stands in for a controller at the bottom of the HTTP pipeline, so nothing reaches the network.
/// Counts every request that a real controller would have received.
/// </summary>
internal sealed class FakeController(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly ConcurrentQueue<long> _requestTimes = new();
    private int _requestCount;

    public int RequestCount => Volatile.Read(ref _requestCount);

    /// <summary>The time between each request and the one before it.</summary>
    public IEnumerable<TimeSpan> GetGaps()
    {
        var times = _requestTimes.ToArray();
        return times.Zip(times.Skip(1), Stopwatch.GetElapsedTime);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requestTimes.Enqueue(Stopwatch.GetTimestamp());
        return respond(Interlocked.Increment(ref _requestCount), cancellationToken);
    }

    public static FakeController Returning(HttpStatusCode status) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)));

    public static FakeController That(Failure failure) => failure switch
    {
        Failure.NotFound => Returning(HttpStatusCode.NotFound),
        Failure.InternalServerError => Returning(HttpStatusCode.InternalServerError),
        Failure.ServiceUnavailable => Returning(HttpStatusCode.ServiceUnavailable),
        Failure.RefusesConnection => new((_, _) => throw new HttpRequestException("Refused.")),
        Failure.ThrowsUnexpectedly => new((_, _) => throw new InvalidOperationException("Unexpected.")),
        Failure.NeverAnswers => new(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable.");
        }),
        Failure.StallsDuringBody => WithBody(ct => Task.Delay(Timeout.Infinite, ct)),
        Failure.DropsDuringBody => WithBody(_ => throw new IOException("Connection lost.")),
        _ => throw new ArgumentOutOfRangeException(nameof(failure))
    };

    private static FakeController WithBody(Func<CancellationToken, Task> write) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenContent(write) }));

    /// <summary>A response whose headers arrive normally but whose body does not.</summary>
    private sealed class BrokenContent(Func<CancellationToken, Task> write) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            write(CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) =>
            write(ct);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

public enum Failure
{
    NotFound,
    InternalServerError,
    ServiceUnavailable,
    RefusesConnection,
    ThrowsUnexpectedly,
    NeverAnswers,
    StallsDuringBody,
    DropsDuringBody
}
