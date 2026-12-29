namespace BmsGateway.Transport.Tcp;

/// <summary>
/// A command for a device that is reached through a raw TCP connection, such as a serial device server.
/// </summary>
/// <remarks>Never log or save the payload: it can contain a security code. Use the name instead.</remarks>
/// <param name="name">Identifies the command, without any secrets.</param>
/// <param name="payload">The bytes to send.</param>
/// <param name="findAnswer">
/// Gets everything received so far and returns the answer to this command, or null if it is not complete yet.
/// It must skip anything else, because the rest of a late answer to an earlier command can arrive first.
/// </param>
public sealed class TcpRequest(string name, ReadOnlyMemory<byte> payload, Func<ReadOnlyMemory<byte>, byte[]?> findAnswer)
{
    public string Name { get; } = name;

    public ReadOnlyMemory<byte> Payload { get; } = payload;

    public byte[]? FindAnswer(ReadOnlyMemory<byte> received) => findAnswer(received);
}
