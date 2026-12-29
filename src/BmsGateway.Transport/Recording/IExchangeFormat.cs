using BmsGateway.Storage.Recording;
using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Recording;

/// <summary>Converts the commands and responses of a device type to what is saved, and back.</summary>
public interface IExchangeFormat<TRequest, TResponse>
{
    Task<RecordedCommand> DescribeAsync(TRequest request, CancellationToken cancellationToken);

    Task<RecordedResponse> EncodeAsync(RecordedCommand command, TResponse response, CancellationToken cancellationToken);

    /// <summary>Recreates the result that the transport returned when the response was saved.</summary>
    TransportResult<TResponse> Decode(RawExchange exchange);
}

/// <param name="Text">The command as readable text. It must not contain secrets.</param>
/// <param name="Identity">
/// The text without anything that changes between runs, such as a session ID. Commands with the same identity
/// ask the same question.
/// </param>
/// <param name="StartsSession">
/// Whether the response is only valid for a while. A saved one cannot be used for commands to a real controller.
/// </param>
public sealed record RecordedCommand(string Text, string Identity, bool StartsSession = false);

/// <param name="Body">The exact bytes.</param>
/// <param name="IsUsable">Whether the client can use the response. False for errors.</param>
/// <param name="StatusCode">The HTTP status, if there is one.</param>
/// <param name="ContentType">The HTTP content type, if there is one.</param>
public sealed record RecordedResponse(byte[] Body, bool IsUsable, int? StatusCode = null, string? ContentType = null);
