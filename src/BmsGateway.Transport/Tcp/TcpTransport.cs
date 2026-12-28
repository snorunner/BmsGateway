using System.Net;
using System.Net.Sockets;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;

namespace BmsGateway.Transport.Tcp;

/// <summary>
/// Sends each command over its own TCP connection. Serial device servers often accept only one connection,
/// so this leaves the device free for others between commands.
/// </summary>
public sealed class TcpTransport : PacedTransport<TcpRequest, byte[]>
{
    private const int MaxAnswerLength = 64 * 1024;

    private readonly IPEndPoint _endpoint;
    private readonly TimeSpan _timeout;
    private readonly ResiliencePipeline<byte[]> _pipeline;
    private readonly TimeProvider _timeProvider;

    /// <param name="endpoint">The address of the device.</param>
    /// <param name="timeout">The time for a command, including its retries.</param>
    /// <param name="requestDelay">Seconds to wait after each request.</param>
    /// <param name="breakDelay">Seconds to wait when the circuit breaker is open.</param>
    /// <param name="pipeline">The retries and the circuit breaker.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock for the timeout.</param>
    public TcpTransport(
        IPEndPoint endpoint,
        TimeSpan timeout,
        int requestDelay,
        int breakDelay,
        ResiliencePipeline<byte[]> pipeline,
        ILogger<TcpTransport>? logger = null,
        TimeProvider? timeProvider = null)
        : base(endpoint?.Address.ToString()!, requestDelay, breakDelay, logger ?? NullLogger<TcpTransport>.Instance)
    {
        _endpoint = endpoint!;
        _timeout = timeout;
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task<TransportResult<byte[]>> SendCoreAsync(TcpRequest request, CancellationToken cancellationToken)
    {
        using var timer = new CancellationTokenSource(_timeout, _timeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);

        try
        {
            return TransportResult<byte[]>.Success(await _pipeline.ExecuteAsync(
                static async (state, ct) => await state.Transport.ExchangeAsync(state.Request, ct),
                (Transport: this, Request: request),
                timeout.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TransportResult<byte[]>.Failure($"No complete answer within {_timeout.TotalSeconds} seconds.");
        }
    }

    /// <exception cref="SocketException">
    /// No connection could be made, so nothing was sent. This is the only failure that may be retried.
    /// </exception>
    /// <exception cref="IOException">The connection failed after that. The device may already be working on the command.</exception>
    private async Task<byte[]> ExchangeAsync(TcpRequest request, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(_endpoint.AddressFamily);
        await client.ConnectAsync(_endpoint, cancellationToken);

        // The stream turns every SocketException into an IOException.
        await using var stream = client.GetStream();
        await stream.WriteAsync(request.Payload, cancellationToken);

        var buffer = new byte[MaxAnswerLength];
        var length = 0;

        while (length < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (count == 0)
                throw new IOException("The connection was closed before the answer was complete.");

            length += count;

            if (request.FindAnswer(buffer.AsMemory(0, length)) is { } answer)
                return answer;
        }

        throw new IOException($"There was no answer in the first {MaxAnswerLength} bytes received.");
    }
}
