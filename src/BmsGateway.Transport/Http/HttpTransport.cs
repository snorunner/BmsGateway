using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Retry;
using Stateless;
using System.Net.Sockets;
using System.Net;

namespace BmsGateway.Transport.Http;

public sealed class HttpTransport : ITransport<HttpRequestMessage, HttpResponseMessage>, IDisposable
{
    private readonly ILogger<HttpTransport> _logger;
    private readonly string _informationalEndpoint;
    private readonly int _requestDelaySeconds;
    private readonly HttpClient _client;
    private readonly StateMachine<TransportState, TransportTrigger> _stateMachine;
    private readonly ResiliencePipeline<HttpResponseMessage> _retryPipeline;

    public TransportState CurrentState => _stateMachine.State;
    public event EventHandler<TransportState>? StateChanged;

    public HttpTransport(
        int requestDelaySeconds = 5,
        int requestTimeoutSeconds = 15,
        double pauseFailureRatio = 0.8,
        int requestRetryCount = 5,
        int circuitBreakDurationSeconds = 1800,
        string informationalEndpoint = "not configured",
        bool keepAlive = false,
        ILogger<HttpTransport>? logger = null)
    {
        // if (!keepAlive)
        // {
        //     var handler = new SocketsHttpHandler
        //     {
        //         PooledConnectionLifetime = TimeSpan.Zero,
        //         PooledConnectionIdleTimeout = TimeSpan.Zero,
        //         ConnectTimeout = TimeSpan.FromSeconds(requestTimeoutSeconds)
        //     };

        //     _client = new HttpClient(handler);
        // }
        // else
        // {
        //     _client = new HttpClient();
        // }

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = keepAlive
                ? TimeSpan.MaxValue
                : TimeSpan.Zero,
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 1
        };

        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(requestTimeoutSeconds)
        };

        _logger = logger ?? NullLogger<HttpTransport>.Instance;

        _requestDelaySeconds = requestDelaySeconds;

        _informationalEndpoint = informationalEndpoint;

        _stateMachine = new StateMachine<TransportState, TransportTrigger>(TransportState.Created);

        var retryBuilder = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = requestRetryCount,
                Delay = TimeSpan.FromSeconds(requestDelaySeconds),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .HandleResult(response => (int)response.StatusCode >= 500)
            })
            .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                MinimumThroughput = 10,
                FailureRatio = pauseFailureRatio,
                SamplingDuration = TimeSpan.FromMinutes(10),
                BreakDuration = TimeSpan.FromSeconds(circuitBreakDurationSeconds),
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .HandleResult(response => (int)response.StatusCode >= 500),
                OnOpened = args =>
                {
                    _logger.LogWarning("Circuit breaker for {InformationalEndpoint} opened. Next attempt in {BreakDuration}", _informationalEndpoint, args.BreakDuration);
                    return ValueTask.CompletedTask;
                }
            });

        retryBuilder.Name = _informationalEndpoint;
        _retryPipeline = retryBuilder.Build();

        ConfigureStateMachine();

        if (_stateMachine.CanFire(TransportTrigger.Start))
            _stateMachine.Fire(TransportTrigger.Start);
    }

    private void ConfigureStateMachine()
    {
        _stateMachine.OnTransitioned(transition => StateChanged?.Invoke(this, transition.Destination));

        _stateMachine.Configure(TransportState.Ready)
            .Permit(TransportTrigger.Send, TransportState.Sending)
            .Permit(TransportTrigger.Stop, TransportState.Stopped)
            .Permit(TransportTrigger.Degrade, TransportState.Degraded);

        _stateMachine.Configure(TransportState.Sending)
            .Permit(TransportTrigger.Success, TransportState.Ready)
            .Permit(TransportTrigger.Fault, TransportState.Ready)
            .Permit(TransportTrigger.Degrade, TransportState.Degraded)
            .Permit(TransportTrigger.Stop, TransportState.Stopped);

        _stateMachine.Configure(TransportState.Degraded)
            .Permit(TransportTrigger.Success, TransportState.Ready)
            .Permit(TransportTrigger.Fault, TransportState.Degraded)
            .Permit(TransportTrigger.Stop, TransportState.Stopped);

        _stateMachine.Configure(TransportState.Stopped)
            .Permit(TransportTrigger.Start, TransportState.Ready);
    }

    public Task StopAsync(CancellationToken _ = default)
    {
        if (_stateMachine.CanFire(TransportTrigger.Stop))
            _stateMachine.Fire(TransportTrigger.Stop);

        _logger.LogInformation("Stopped HttpTransport for {InformationalEndpoint}!", _informationalEndpoint);
        return Task.CompletedTask;
    }

    public async Task<TransportResult<HttpResponseMessage>> SendAsync(HttpRequestMessage requestMessage, CancellationToken cancellationToken = default)
    {
        if (_stateMachine.CanFire(TransportTrigger.Send))
        {
            _stateMachine.Fire(TransportTrigger.Send);
        }
        else
        {
            throw new InvalidOperationException($"Cannot send message on {_informationalEndpoint} when state is {_stateMachine.State}");
        }

        TransportResult<HttpResponseMessage> result;
        TransportTrigger nextTrigger = TransportTrigger.Fault;

        try
        {
            var response = await _retryPipeline.ExecuteAsync(
                async ct => await _client.SendAsync(requestMessage, ct),
                cancellationToken);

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
        catch (Exception e)
        {
            nextTrigger = TransportTrigger.Fault;
            result = TransportResult<HttpResponseMessage>.Failure($"An unexpected error occurred while sending: {e.Message}");
        }
        finally
        {
            if (_stateMachine.CanFire(nextTrigger))
            {
                _stateMachine.Fire(nextTrigger);
            }
        }

        return result;
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}