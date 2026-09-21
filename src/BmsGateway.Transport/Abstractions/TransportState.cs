namespace BmsGateway.Transport.Abstractions;

public enum TransportState
{
    Created,
    Ready,
    Sending,
    Stopped,
    Paused,
    Faulted
}