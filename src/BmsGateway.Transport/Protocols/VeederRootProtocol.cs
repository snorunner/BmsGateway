using System.Globalization;
using System.Text;
using BmsGateway.Transport.Tcp;

namespace BmsGateway.Transport.Protocols;

/// <summary>
/// The serial protocol of Veeder-Root TLS-300 and TLS-350 consoles, in the computer format
/// (manual 576013-635 Rev. U).
/// </summary>
/// <param name="securityCode">6 characters, or empty if the console does not require one.</param>
public sealed class VeederRootProtocol(string? securityCode = null)
{
    private const char StartOfMessage = '\x01';
    private const string UnknownCommand = "9999FF1B";
    private const string EndOfData = "&&";
    private const int ChecksumLength = 4;
    private const int FunctionCodeLength = 6;
    private const int TimestampLength = 10;

    private readonly string _securityCode = securityCode ?? string.Empty;

    /// <summary>Creates the command for a report about all tanks or sensors at once.</summary>
    public TcpRequest CreateRequest(VeederRootReport report)
    {
        if (!Enum.IsDefined(report))
            throw new ArgumentOutOfRangeException(nameof(report));

        // The lower case i makes it an inquiry. With an s, the same number would change something.
        var functionCode = $"i{(int)report:X3}00";
        var payload = Encoding.ASCII.GetBytes($"{StartOfMessage}{_securityCode}{functionCode}");

        return new TcpRequest(functionCode, payload, received => FindAnswer(received.Span, functionCode));
    }

    /// <returns>
    /// The data of an answer without the console's date and time, or null if the console does not know the report.
    /// </returns>
    /// <exception cref="FormatException">The answer is too short.</exception>
    public static string? GetData(byte[] answer)
    {
        var text = Encoding.ASCII.GetString(answer);
        if (text == StartOfMessage + UnknownCommand)
            return null;

        var start = 1 + FunctionCodeLength + TimestampLength;
        var end = text.Length - ChecksumLength - EndOfData.Length;

        return start <= end ? text[start..end] : throw new FormatException("The answer has no date and time.");
    }

    /// <summary>
    /// Looks for the complete answer to a command, from its start up to and including its checksum. The character
    /// after that is ignored, because it can be changed in the settings of the console.
    /// </summary>
    private static byte[]? FindAnswer(ReadOnlySpan<byte> received, string functionCode)
    {
        // The highest bit can be a parity bit.
        var characters = new char[received.Length];
        for (var i = 0; i < received.Length; i++)
            characters[i] = (char)(received[i] & 0x7F);

        var text = new string(characters);

        for (var start = text.IndexOf(StartOfMessage); start >= 0; start = text.IndexOf(StartOfMessage, start + 1))
        {
            var message = text.AsSpan(start + 1);

            if (message.StartsWith(UnknownCommand))
                return Encoding.ASCII.GetBytes(StartOfMessage + UnknownCommand);

            if (message.StartsWith(functionCode) && FindEnd(text, start) is { } end)
                return Encoding.ASCII.GetBytes(text[start..end]);
        }

        return null;
    }

    private static int? FindEnd(string text, int start)
    {
        var sum = 0;
        var summedUpTo = start;

        // A product label can contain the same characters, so only a correct checksum marks the end.
        for (var i = text.IndexOf(EndOfData, start, StringComparison.Ordinal);
             i >= 0 && i + EndOfData.Length + ChecksumLength <= text.Length;
             i = text.IndexOf(EndOfData, i + 1, StringComparison.Ordinal))
        {
            var checksumStart = i + EndOfData.Length;
            for (; summedUpTo < checksumStart; summedUpTo++)
                sum += text[summedUpTo];

            if (ushort.TryParse(
                    text.AsSpan(checksumStart, ChecksumLength), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out var checksum) &&
                ((sum + checksum) & 0xFFFF) == 0)
            {
                return checksumStart + ChecksumLength;
            }
        }

        return null;
    }
}
