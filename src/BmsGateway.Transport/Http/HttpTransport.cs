using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BmsGateway.Transport.Http;

public sealed class HttpTransport : PacedTransport<HttpRequestMessage, HttpResponseMessage>
{
    private readonly IHttpClientFactory _clientFactory;
    private readonly string _httpClientName;

    public HttpTransport(
        IHttpClientFactory clientFactory,
        string httpClientName,
        int requestDelay,
        int breakDelay,
        ILogger<HttpTransport>? logger = null)
        : base(httpClientName, requestDelay, breakDelay, logger ?? NullLogger<HttpTransport>.Instance)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _httpClientName = httpClientName;
    }

    protected override async Task<TransportResult<HttpResponseMessage>> SendCoreAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // Create client from factory. Resilience handlers (Retry, Circuit Breaker)
        // are bound to this named client inside DI setup.
        var client = _clientFactory.CreateClient(_httpClientName);

        var response = await client.SendAsync(request, cancellationToken);

        return response.IsSuccessStatusCode
            ? TransportResult<HttpResponseMessage>.Success(response)
            : TransportResult<HttpResponseMessage>.Failure(response, $"Request failed with status code: {(int)response.StatusCode} {response.StatusCode}");
    }
}
