using System.Text;
using ZstdNet;

namespace BmsGateway.Cloud.Utils;

public static class HubCompressor
{
    public static string ZstdB64Compress(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var input = Encoding.UTF8.GetBytes(raw);

        using var compressor = new Compressor();
        var compressed = compressor.Wrap(input);

        return Convert.ToBase64String(compressed);
    }
}
