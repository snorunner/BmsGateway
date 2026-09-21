namespace BmsGateway.Transport.Abstractions;

public interface ITransport<TRequest, TResponse>
{
    Task<TransportResult<TResponse>> SendAsync(TRequest request, CancellationToken cancellationToken = default);
}