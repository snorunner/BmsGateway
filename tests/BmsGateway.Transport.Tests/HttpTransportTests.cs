using System.Diagnostics;
using System.Net;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Http;
using Polly.CircuitBreaker;

namespace BmsGateway.Transport.Tests;

/// <summary>The rules that keep a controller from being overloaded, whatever the outcome of a request.</summary>
public sealed class HttpTransportTests
{
    private static HttpTransport Create(
        Func<CancellationToken, Task<HttpResponseMessage>> respond, int requestDelay = 0) =>
        new(new FakeClientFactory(respond), "192.0.2.1", requestDelay, breakDelay: 0);

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status) =>
        Task.FromResult(new HttpResponseMessage(status));

    private static HttpRequestMessage Request() => new(HttpMethod.Get, "");

    [Fact]
    public async Task A_successful_answer_is_passed_on()
    {
        await using var transport = Create(_ => Answer(HttpStatusCode.OK));

        var result = await transport.SendAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal(HttpStatusCode.OK, result.Value!.StatusCode);
        Assert.Equal(TransportState.Ready, transport.CurrentState);
    }

    [Fact]
    public async Task An_error_status_is_a_failure_that_keeps_the_answer()
    {
        await using var transport = Create(_ => Answer(HttpStatusCode.InternalServerError));

        var result = await transport.SendAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Equal(HttpStatusCode.InternalServerError, result.Value!.StatusCode);
        Assert.Contains("InternalServerError", result.ErrorMessage);
        Assert.Equal(TransportState.Ready, transport.CurrentState);
    }

    [Fact]
    public async Task An_exception_is_a_failure_and_the_next_request_still_works()
    {
        var fail = true;
        await using var transport = Create(_ =>
            fail ? throw new HttpRequestException("Offline.") : Answer(HttpStatusCode.OK));

        var failed = await transport.SendAsync(Request());
        fail = false;

        Assert.False(failed.IsSuccess);
        Assert.Contains("Offline.", failed.ErrorMessage);
        Assert.True((await transport.SendAsync(Request())).IsSuccess);
    }

    /// <summary>That the breaker is open says nothing about what is wrong with the controller.</summary>
    [Fact]
    public async Task While_the_breaker_is_open_the_reason_is_the_failure_before_it()
    {
        Exception error = new HttpRequestException("Offline.");
        await using var transport = Create(_ => throw error);
        await transport.SendAsync(Request());

        error = new BrokenCircuitException();
        await transport.SendAsync(Request());
        var result = await transport.SendAsync(Request());

        Assert.StartsWith("Not sent", result.ErrorMessage);
        Assert.EndsWith("Offline.", result.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task There_is_a_pause_after_every_request(bool fails)
    {
        await using var transport = Create(
            _ => fails ? throw new HttpRequestException("Offline.") : Answer(HttpStatusCode.OK), requestDelay: 1);
        var start = Stopwatch.GetTimestamp();

        await transport.SendAsync(Request());

        Assert.True(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(950));
    }

    [Fact]
    public async Task A_second_request_is_refused_while_one_is_running()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        var requests = 0;
        await using var transport = Create(_ =>
        {
            requests++;
            return answer.Task;
        });
        var first = transport.SendAsync(Request());

        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Request()));

        answer.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
        Assert.True((await first).IsSuccess);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Cancelling_reaches_the_caller_and_leaves_the_transport_usable()
    {
        await using var transport = Create(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable.");
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.SendAsync(Request(), cts.Token));

        Assert.Equal(TransportState.Ready, transport.CurrentState);
    }

    [Fact]
    public async Task Nothing_is_sent_while_stopped()
    {
        var requests = 0;
        await using var transport = Create(_ =>
        {
            requests++;
            return Answer(HttpStatusCode.OK);
        });

        await transport.StopAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(Request()));
        Assert.Equal(0, requests);

        await transport.StartAsync();
        Assert.True((await transport.SendAsync(Request())).IsSuccess);
    }

    private sealed class FakeClientFactory(Func<CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("http://192.0.2.1/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(cancellationToken);
    }
}
