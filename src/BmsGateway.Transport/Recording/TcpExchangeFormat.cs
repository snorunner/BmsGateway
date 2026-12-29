using BmsGateway.Storage.Recording;
using BmsGateway.Transport.Abstractions;
using BmsGateway.Transport.Tcp;

namespace BmsGateway.Transport.Recording;

/// <summary>For raw TCP connections. The transport only returns complete answers, so all of them are usable.</summary>
public sealed class TcpExchangeFormat : IExchangeFormat<TcpRequest, byte[]>
{
    // Not the payload, which can contain a security code.
    public Task<RecordedCommand> DescribeAsync(TcpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new RecordedCommand(request.Name, request.Name));

    public Task<RecordedResponse> EncodeAsync(
        RecordedCommand command, byte[] response, CancellationToken cancellationToken) =>
        Task.FromResult(new RecordedResponse(response, IsUsable: true));

    public TransportResult<byte[]> Decode(RawExchange exchange) =>
        TransportResult<byte[]>.Success(exchange.RawResponse);
}
