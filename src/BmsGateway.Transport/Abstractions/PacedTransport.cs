using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Stateless;

namespace BmsGateway.Transport.Abstractions;

/// <summary>
/// The rules that keep a controller from being overloaded, for every kind of connection: a pause after each
/// request, including failed ones, and a rest while the circuit breaker is open.
/// </summary>
/// <remarks>
/// Retries and the circuit breaker itself belong to <see cref="SendCoreAsync"/>, because what counts as a
/// failure depends on the connection.
/// </remarks>
public abstract class PacedTransport<TRequest, TResponse> : ITransport<TRequest, TResponse>, IAsyncDisposable
{
    private readonly ILogger _logger;
    private readonly string _endpointName;
    private readonly TimeSpan _requestDelay;
    private readonly TimeSpan _breakDelay;

    private readonly StateMachine<TransportState, TransportTrigger> _stateMachine;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private string? _lastFailure;

    public TransportState CurrentState => _stateMachine.State;
    public event EventHandler<TransportState>? StateChanged;

    /// <param name="endpointName">Identifies the controller in the log, normally its IP.</param>
    /// <param name="requestDelay">Seconds to wait after each request.</param>
    /// <param name="breakDelay">Seconds to wait when the circuit breaker is open.</param>
    /// <param name="logger">The logger.</param>
    protected PacedTransport(string endpointName, int requestDelay, int breakDelay, ILogger logger)
    {
        _endpointName = endpointName ?? throw new ArgumentNullException(nameof(endpointName));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _requestDelay = TimeSpan.FromSeconds(requestDelay);
        _breakDelay = TimeSpan.FromSeconds(breakDelay);

        _stateMachine = new StateMachine<TransportState, TransportTrigger>(TransportState.Created);
        ConfigureStateMachine();

        _stateMachine.Fire(TransportTrigger.Start);
    }

    /// <summary>
    /// Sends one request and waits for its answer. May throw: every exception except cancellation becomes a
    /// failed result.
    /// </summary>
    protected abstract Task<TransportResult<TResponse>> SendCoreAsync(TRequest request, CancellationToken cancellationToken);

    private void ConfigureStateMachine()
    {
        _stateMachine.OnTransitioned(transition => StateChanged?.Invoke(this, transition.Destination));

        _stateMachine.Configure(TransportState.Created)
            .Permit(TransportTrigger.Start, TransportState.Ready);

        _stateMachine.Configure(TransportState.Ready)
            .Permit(TransportTrigger.Send, TransportState.Sending)
            // .Permit(TransportTrigger.Degrade, TransportState.Degraded)
            .Permit(TransportTrigger.Stop, TransportState.Stopped);


        _stateMachine.Configure(TransportState.Sending)
            .Permit(TransportTrigger.Success, TransportState.Ready)
            .Permit(TransportTrigger.Fault, TransportState.Ready)
            // .Permit(TransportTrigger.Degrade, TransportState.Degraded)
            .Permit(TransportTrigger.Stop, TransportState.Stopped);

        // _stateMachine.Configure(TransportState.Degraded)
        //     .Permit(TransportTrigger.Success, TransportState.Ready)
        //     .Permit(TransportTrigger.Fault, TransportState.Degraded)
        //     .Permit(TransportTrigger.Stop, TransportState.Stopped);

        _stateMachine.Configure(TransportState.Stopped)
            .Permit(TransportTrigger.Start, TransportState.Ready);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _stateLock.WaitAsync(cancellationToken);
        try
        {
            if (_stateMachine.CanFire(TransportTrigger.Start))
            {
                _stateMachine.Fire(TransportTrigger.Start);
                _logger.LogInformation("Started {Transport} for endpoint name: {ClientName}", GetType().Name, _endpointName);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _stateLock.WaitAsync(cancellationToken);
        try
        {
            if (_stateMachine.CanFire(TransportTrigger.Stop))
            {
                _stateMachine.Fire(TransportTrigger.Stop);
                _logger.LogInformation("Stopped {Transport} for endpoint name: {ClientName}", GetType().Name, _endpointName);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<TransportResult<TResponse>> SendAsync(TRequest request, CancellationToken cancellationToken = default)
    {
        await _stateLock.WaitAsync(cancellationToken);
        try
        {
            if (_stateMachine.CanFire(TransportTrigger.Send))
            {
                _stateMachine.Fire(TransportTrigger.Send);
            }
            else
            {
                throw new InvalidOperationException($"Cannot send message on {_endpointName} when state is {_stateMachine.State}");
            }
        }
        finally
        {
            _stateLock.Release();
        }

        TransportResult<TResponse> result;
        TransportTrigger nextTrigger = TransportTrigger.Fault;

        try
        {
            result = await SendCoreAsync(request, cancellationToken);
            nextTrigger = result.IsSuccess ? TransportTrigger.Success : TransportTrigger.Fault;
            if (!result.IsSuccess)
                _lastFailure = result.ErrorMessage;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled the request, so there is no result to return.
            throw;
        }
        catch (BrokenCircuitException e)
        {
            _logger.LogWarning("Excessive failures on IP {IP}. Resting for {Seconds} seconds", _endpointName, _breakDelay.TotalSeconds);
            result = TransportResult<TResponse>.Failure(
                $"Not sent, because too many requests failed. The last reason: {_lastFailure ?? e.InnerException?.Message ?? "unknown"}");
            await Task.Delay(_breakDelay, cancellationToken);
            _logger.LogInformation("Break over for IP {IP}", _endpointName);
        }
        catch (Exception e)
        {
            _lastFailure = $"An unexpected error occurred while sending: {e.Message}";
            result = TransportResult<TResponse>.Failure(_lastFailure);
        }
        finally
        {
            await _stateLock.WaitAsync();
            try
            {
                if (_stateMachine.CanFire(nextTrigger))
                {
                    _stateMachine.Fire(nextTrigger);
                }
            }
            finally
            {
                _stateLock.Release();
            }

            try
            {
                await Task.Delay(_requestDelay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {

            }
        }

        return result;
    }

    public ValueTask DisposeAsync()
    {
        _stateLock.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
