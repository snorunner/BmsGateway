namespace BmsGateway.Transport.Abstractions;

public enum TransportState
{
    Created,
    Ready,
    Degraded,
    Sending,
    Stopped
}