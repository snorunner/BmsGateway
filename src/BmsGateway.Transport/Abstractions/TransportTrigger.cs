namespace BmsGateway.Transport.Abstractions;

public enum TransportTrigger
{
    Start,
    Stop,
    Degrade,
    Send,
    Success,
    Fault
}
