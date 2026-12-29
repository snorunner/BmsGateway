using System.Net;
using BmsGateway.Storage.Recording;
using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Recording;

/// <summary>What the HTTP controllers have in common.</summary>
public abstract class HttpExchangeFormat : IExchangeFormat<HttpRequestMessage, HttpResponseMessage>
{
    public abstract Task<RecordedCommand> DescribeAsync(HttpRequestMessage request, CancellationToken cancellationToken);

    /// <summary>Whether the client can use the content of a successful response. May throw if it cannot.</summary>
    protected abstract bool IsUsable(RecordedCommand command, string content);

    public async Task<RecordedResponse> EncodeAsync(
        RecordedCommand command, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var isUsable = false;

        if (response.IsSuccessStatusCode)
        {
            try
            {
                isUsable = IsUsable(command, await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Malformed. Still saved, because these are useful to look at.
            }
        }

        // Not validated, so that a wrong header is saved too.
        var contentType = response.Content.Headers.NonValidated.TryGetValues("Content-Type", out var values)
            ? values.ToString()
            : null;

        return new RecordedResponse(body, isUsable, (int)response.StatusCode, contentType);
    }

    public TransportResult<HttpResponseMessage> Decode(RawExchange exchange)
    {
        var response = new HttpResponseMessage((HttpStatusCode)exchange.StatusCode!.Value)
        {
            Content = new ByteArrayContent(exchange.RawResponse)
        };

        if (exchange.ContentType is not null)
            response.Content.Headers.TryAddWithoutValidation("Content-Type", exchange.ContentType);

        return response.IsSuccessStatusCode
            ? TransportResult<HttpResponseMessage>.Success(response)
            : TransportResult<HttpResponseMessage>.Failure(response, $"The saved response has status code: {response.StatusCode}");
    }
}
