using System.Text.Json.Nodes;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;

namespace BmsGateway.Transport.Protocols;

/// <summary>Turns answers into JSON, and keeps the reason if that is not possible.</summary>
internal static class ResponseReader
{
    private const int MaxLoggedLength = 200; // Enough to recognise an error page.

    /// <summary>Converts the body of a successful answer. A request that failed keeps its own reason.</summary>
    public static async Task<TransportResult<JsonNode>> ReadAsync(
        TransportResult<HttpResponseMessage> response,
        Func<HttpContent, Task<string>> readBody,
        Func<string, JsonNode?> parse,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccess || response.Value is null)
            return TransportResult<JsonNode>.Failure(response.ErrorMessage ?? "There was no answer.");

        var body = "";
        try
        {
            body = await readBody(response.Value.Content);

            return parse(body) is { } json
                ? TransportResult<JsonNode>.Success(json)
                : Unreadable("It contains no value.", body);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            return Unreadable(e.Message, body);
        }
    }

    /// <returns>The answer, or null if the request failed. The reason is then in the log.</returns>
    public static JsonNode? GetValueOrLog(
        this TransportResult<JsonNode> result, ILogger logger, string ip, string command)
    {
        if (result.IsSuccess)
            return result.Value;

        logger.LogWarning("Request {Command} to IP {IP} failed: {Reason}", command, ip, result.ErrorMessage);
        return null;
    }

    private static TransportResult<JsonNode> Unreadable(string reason, string body)
    {
        // Without line breaks and other control characters, so that it stays on one line of the log.
        var start = body.Take(MaxLoggedLength).Select(c => char.IsControl(c) ? ' ' : c);

        return TransportResult<JsonNode>.Failure(
            $"The answer could not be read. {reason} It starts with: {string.Concat(start)}");
    }
}
