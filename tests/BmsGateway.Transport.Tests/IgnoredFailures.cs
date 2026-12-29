using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Tests;

internal sealed class IgnoredFailures : IRequestFailureSink
{
    public void RequestFailed(string ip, string command, string reason)
    {
    }
}
