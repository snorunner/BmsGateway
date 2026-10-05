using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly.CircuitBreaker;
using Stateless;

namespace BmsGateway.Transport.Http;

public sealed class HttpTransport : ITransport<HttpRequestMessage, HttpResponseMessage>, IAsyncDisposable
{
    private readonly ILogger<HttpTransport> _logger;
    private readonly IHttpClientFactory _clientFactory;
    private readonly string _httpClientName;
    private readonly TimeSpan _requestDelay;
    private readonly TimeSpan _breakDelay;

    private readonly StateMachine<TransportState, TransportTrigger> _stateMachine;
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    public TransportState CurrentState => _stateMachine.State;
    public event EventHandler<TransportState>? StateChanged;

    public HttpTransport(
        IHttpClientFactory clientFactory,
        string httpClientName,
        int requestDelay,
        int breakDelay,
        ILogger<HttpTransport>? logger = null)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _httpClientName = httpClientName ?? throw new ArgumentNullException(nameof(httpClientName));
        _logger = logger ?? NullLogger<HttpTransport>.Instance;
        _requestDelay = TimeSpan.FromSeconds(requestDelay);
        _breakDelay = TimeSpan.FromSeconds(breakDelay);

        _stateMachine = new StateMachine<TransportState, TransportTrigger>(TransportState.Created);
        ConfigureStateMachine();

        _stateMachine.Fire(TransportTrigger.Start);
    }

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
                _logger.LogInformation("Started HttpTransport for endpoint name: {ClientName}", _httpClientName);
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
                _logger.LogInformation("Stopped HttpTransport for endpoint name: {ClientName}", _httpClientName);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<TransportResult<HttpResponseMessage>> SendAsync(HttpRequestMessage requestMessage, CancellationToken cancellationToken = default)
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
                throw new InvalidOperationException($"Cannot send message on {_httpClientName} when state is {_stateMachine.State}");
            }
        }
        finally
        {
            _stateLock.Release();
        }

        TransportResult<HttpResponseMessage> result;
        TransportTrigger nextTrigger = TransportTrigger.Fault;

        try
        {
            // Create client from factory. Resilience handlers (Retry, Circuit Breaker) 
            // are bound to this named client inside DI setup.
            var client = _clientFactory.CreateClient(_httpClientName);

            var response = await client.SendAsync(requestMessage, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                nextTrigger = TransportTrigger.Success;
                result = TransportResult<HttpResponseMessage>.Success(response);
            }
            else
            {
                nextTrigger = TransportTrigger.Fault;
                result = TransportResult<HttpResponseMessage>.Failure(response, $"Request failed with status code: {response.StatusCode}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller requested cancellation directly — do not treat as a transport fault state transition, or handle gracefully
            nextTrigger = TransportTrigger.Fault;
            result = TransportResult<HttpResponseMessage>.Failure("The request was canceled by the caller.");
            throw;
        }
        catch (BrokenCircuitException)
        {
            nextTrigger = TransportTrigger.Fault;
            _logger.LogWarning("Excessive failures on IP {IP}. Resting for {Seconds} seconds", _httpClientName, _breakDelay.TotalSeconds);
            result = TransportResult<HttpResponseMessage>.Failure("The circuit was opened by the retry policy.");
            await Task.Delay(_breakDelay, cancellationToken);
            _logger.LogInformation("Break over for IP {IP}", _httpClientName);
        }
        catch (Exception e)
        {
            nextTrigger = TransportTrigger.Fault;
            result = TransportResult<HttpResponseMessage>.Failure($"An unexpected error occurred while sending: {e.Message}");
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
        return ValueTask.CompletedTask;
    }
}