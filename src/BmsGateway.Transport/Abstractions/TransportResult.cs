namespace BmsGateway.Transport.Abstractions;

public sealed class TransportResult<T>
{
    public T? Value { get; init; }
    public bool IsSuccess { get; init; }
    public string? ErrorMessage { get; init; }

    public static TransportResult<T> Success(T value) => new()
    {
        Value = value,
        IsSuccess = true
    };

    public static TransportResult<T> Failure(string errorMessage) => new()
    {
        IsSuccess = false,
        ErrorMessage = errorMessage
    };

    public static TransportResult<T> Failure(T value, string errorMessage) => new()
    {
        Value = value,
        IsSuccess = false,
        ErrorMessage = errorMessage
    };
}