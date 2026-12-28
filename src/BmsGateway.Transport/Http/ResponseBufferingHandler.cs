namespace BmsGateway.Transport.Http;

/// <summary>
/// Reads the whole response before handing it to the outer handlers.
/// </summary>
/// <remarks>
/// Must be the innermost handler. <see cref="HttpClient"/> only reads the body after all handlers have finished,
/// so without this, a controller that stalls halfway through its response would count as a success
/// for the circuit breaker.
/// </remarks>
public sealed class ResponseBufferingHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        try
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            return response;
        }
        catch (HttpRequestException e)
        {
            response.Dispose();

            // The retry policy repeats HttpRequestExceptions. The controller has already done the work here,
            // so use a type that counts as a failure but is not retried.
            throw new IOException("The controller did not send a complete response.", e);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
