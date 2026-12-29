namespace BmsGateway.Transport.Abstractions;

/// <summary>Is told the result of every request, once, however many retries it took.</summary>
public interface IRequestHealth
{
    /// <summary>The controller gave an answer that could be read.</summary>
    void RequestSucceeded(string ip);

    /// <summary>There was no answer, an error status, or an answer that could not be read.</summary>
    void RequestFailed(string ip, string command, string reason);
}
