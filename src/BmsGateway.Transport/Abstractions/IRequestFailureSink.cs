namespace BmsGateway.Transport.Abstractions;

/// <summary>Is told about every request that failed, including answers that could not be read.</summary>
public interface IRequestFailureSink
{
    void RequestFailed(string ip, string command, string reason);
}
