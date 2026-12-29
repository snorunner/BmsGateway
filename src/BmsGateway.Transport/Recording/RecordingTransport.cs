using System.Security.Cryptography;
using System.Text;
using BmsGateway.Storage.Recording;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Transport.Recording;

/// <summary>
/// Saves the responses of a controller, answers commands with saved responses, or both: then only commands
/// without a saved response are sent.
/// </summary>
/// <remarks>
/// It is outside the real transport, so saving happens after the pause that follows a request, and has no effect
/// on timeouts, retries or the circuit breaker.
/// </remarks>
/// <param name="live">The connection to the controller, or null to never contact it.</param>
/// <param name="replay">Whether to look for a saved response first.</param>
/// <param name="format">Converts commands and responses.</param>
/// <param name="store">The saved responses.</param>
/// <param name="deviceType">The type of the controller.</param>
/// <param name="ip">The IP of the controller.</param>
/// <param name="logger">The logger.</param>
public sealed class RecordingTransport<TRequest, TResponse>(
    ITransport<TRequest, TResponse>? live,
    bool replay,
    IExchangeFormat<TRequest, TResponse> format,
    RecordingStore store,
    string deviceType,
    string ip,
    ILogger logger) : ITransport<TRequest, TResponse>
{
    private const int MaxLoggedLength = 200; // Some commands list every sensor of a site.

    public async Task<TransportResult<TResponse>> SendAsync(TRequest request, CancellationToken cancellationToken = default)
    {
        if (replay)
        {
            var command = await format.DescribeAsync(request, cancellationToken);

            // An old session would make the controller refuse the commands that are sent to it.
            if (live is null || !command.StartsSession)
            {
                // With a connection, asking again is better than repeating an error.
                var saved = await store.FindAsync(
                    deviceType, ip, GetKey(command), orUnusable: live is null, cancellationToken);

                if (saved is not null)
                    return format.Decode(saved);
            }

            if (live is null)
            {
                var text = command.Text.Length > MaxLoggedLength ? $"{command.Text[..MaxLoggedLength]}..." : command.Text;
                logger.LogWarning("There is no saved response from {IP} to {Command}", ip, text);
                return TransportResult<TResponse>.Failure("There is no saved response to this command.");
            }
        }

        var result = await live!.SendAsync(request, cancellationToken);

        if (result.Value is not null)
            await TrySaveAsync(request, result.Value);

        return result;
    }

    // Not cancelled at shutdown: the controller has already done the work, and saving is quick.
    private async Task TrySaveAsync(TRequest request, TResponse response)
    {
        try
        {
            var command = await format.DescribeAsync(request, CancellationToken.None);
            var recorded = await format.EncodeAsync(command, response, CancellationToken.None);

            await store.SaveAsync(new RawExchange
            {
                DeviceType = deviceType,
                Ip = ip,
                LookupKey = GetKey(command),
                RawCommand = command.Text,
                RawResponse = recorded.Body,
                StatusCode = recorded.StatusCode,
                ContentType = recorded.ContentType,
                IsUsable = recorded.IsUsable
            });
        }
        catch (Exception e)
        {
            // Polling matters more than the recording.
            logger.LogError(e, "Could not save a response from {IP}", ip);
        }
    }

    // Hashed, because the text can be long.
    private static string GetKey(RecordedCommand command) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command.Identity)));
}
