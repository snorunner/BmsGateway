using BmsGateway.Transport.Abstractions;

namespace BmsGateway.Transport.Tests;

internal sealed class IgnoredHealth : IRequestHealth
{
    public void RequestSucceeded(string ip)
    {
    }

    public void RequestFailed(string ip, string command, string reason)
    {
    }
}
