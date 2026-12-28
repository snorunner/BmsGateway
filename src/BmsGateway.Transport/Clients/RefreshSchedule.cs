namespace BmsGateway.Transport.Clients;

/// <summary>
/// Decides when to request a list that rarely changes. A list that was stored is due again after the interval.
/// One that was not is retried sooner, because other commands need it, but less and less often.
/// </summary>
/// <param name="interval">The time between requests while they succeed.</param>
/// <param name="timeProvider">The clock.</param>
/// <param name="requires">A list that this one is based on. While that one is failing, this one waits.</param>
internal sealed class RefreshSchedule(TimeSpan interval, TimeProvider timeProvider, RefreshSchedule? requires = null)
{
    internal static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMinutes(10);

    private DateTimeOffset _dueAt = DateTimeOffset.MinValue;
    private TimeSpan _retryDelay = FirstRetryDelay;
    private bool _hasFailed;

    public bool IsWaiting => requires?._hasFailed == true;

    public bool IsDue => !IsWaiting && timeProvider.GetUtcNow() >= _dueAt;

    /// <summary>Records whether the latest request was answered and stored.</summary>
    public void Record(bool stored)
    {
        _hasFailed = !stored;
        _dueAt = timeProvider.GetUtcNow() + (stored ? interval : _retryDelay);
        _retryDelay = stored ? FirstRetryDelay : TimeSpan.FromTicks(Math.Min(_retryDelay.Ticks * 2, interval.Ticks));
    }
}
