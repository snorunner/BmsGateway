using System.ComponentModel.DataAnnotations;
using BmsGateway.Transport.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Retry;
using Stateless;


namespace BmsGateway.Transport.Http;

public sealed class HttpTransport : ITransport<HttpRequestMessage, HttpResponseMessage>, IDisposable
{
    private readonly ILogger<HttpTransport> _logger;

    private readonly HttpClient _client;
    private readonly StateMachine<TransportState, TransportTrigger> _stateMachine;
    private readonly ResiliencePipeline<HttpResponseMessage> _retryPipeline;

    private int consecutiveFaults;

    public HttpTransport(ILogger<HttpTransport>? logger = null)
    {
        // TODO: Enable kill-on request (maybe optionally...?)
        // SocketsHttpHandler configured to force fresh connections per request (satisfying 
        // the Danfoss manual requirement) while preventing socket exhaustion in .NET.
      //  var handler = new SocketsHttpHandler
      //  {
       //     PooledConnectionLifetime = TimeSpan.Zero,
       //     PooledConnectionIdleTimeout = TimeSpan.Zero,
        //    ConnectTimeout = TimeSpan.FromSeconds(10)
       // };

       // _client = new HttpClient(handler);
        _logger = logger ?? NullLogger<HttpTransport>.Instance;
        _client = new HttpClient();
        _stateMachine = new StateMachine<TransportState, TransportTrigger>(TransportState.Created);

        // TODO: Make configurable
        _retryPipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(5),
                BackoffType = DelayBackoffType.Linear,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .HandleResult(response => !response.IsSuccessStatusCode)
            })
            .Build();

        ConfigureStateMachine();
    }

    private void ConfigureStateMachine()
    {
        _stateMachine.Configure(TransportState.Created)
            .Permit(
                TransportTrigger.Start,
                TransportState.Ready)
            .Permit(
                TransportTrigger.Stop,
                TransportState.Stopped);

        _stateMachine.Configure(TransportState.Ready)
            .Permit(
                TransportTrigger.Stop,
                TransportState.Stopped)
            .Permit(
                TransportTrigger.Send,
                TransportState.Sending);

        _stateMachine.Configure(TransportState.Sending)
            .Permit(
                TransportTrigger.Fault,
                TransportState.Faulted
            )
            .Permit(
                TransportTrigger.Success,
                TransportState.Ready
            ).Permit(
                TransportTrigger.Stop,
                TransportState.Stopped
            );

        _stateMachine.Configure(TransportState.Faulted)
            .Permit(
                TransportTrigger.Pause,
                TransportState.Paused
            )
            .Permit(
                TransportTrigger.Stop,
                TransportState.Stopped
            );

        _stateMachine.Configure(TransportState.Paused)
            .Permit(
                TransportTrigger.Start,
                TransportState.Ready
            )
            .Permit(
                TransportTrigger.Stop,
                TransportState.Stopped
            );
    }

    public Task StartAsync(CancellationToken _ = default)
    {
        _stateMachine.Fire(TransportTrigger.Start);
        // TODO: put any pre-validation tasks into this section
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken _ = default)
    {
        _stateMachine.Fire(TransportTrigger.Stop);
        _logger.LogInformation("Stopped HttpTransport!");
        return Task.CompletedTask;
    }

    public async Task<TransportResult<HttpResponseMessage>> SendAsync(HttpRequestMessage requestMessage, CancellationToken cancellationToken = default)
    {
        if (_stateMachine.State == TransportState.Created)
            await StartAsync();

        if (_stateMachine.CanFire(TransportTrigger.Send))
        {
            _stateMachine.Fire(TransportTrigger.Send);
        }
        else
        {
            throw new InvalidOperationException($"Cannot send message when state is {_stateMachine.State}");
        }

        String requestAddress = requestMessage.RequestUri?.AbsoluteUri ?? string.Empty;

        try
        {
            var response = await _retryPipeline.ExecuteAsync(
                async ct => await _client.SendAsync(requestMessage, ct),
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                consecutiveFaults = 0;
                _stateMachine.Fire(TransportTrigger.Success);
                return TransportResult<HttpResponseMessage>.Success(response);
            }
            else
            {
                await HandleFaultSequenceAsync(requestAddress);
                return TransportResult<HttpResponseMessage>.Failure(response, $"Request failed with status code: {response.StatusCode}");
            }
        }
        catch (Exception e)
        {
            await HandleFaultSequenceAsync(requestAddress);
            return TransportResult<HttpResponseMessage>.Failure($"An unexpected error occured while sending {e}.");
        }
    }

    private async Task HandleFaultSequenceAsync(String requestAddress)
    {
        // TODO: Make configurable
        consecutiveFaults++;
        _stateMachine.Fire(TransportTrigger.Fault);

        if (consecutiveFaults > 6)
        {
            _stateMachine.Fire(TransportTrigger.Stop);
            _logger.LogError("Permanently stopping {RequestAddress} transport after excessive faults", requestAddress);
        }
        else if (consecutiveFaults > 3)
        {
            _stateMachine.Fire(TransportTrigger.Pause);
            _logger.LogWarning("{RequestAddress} entered a paused state after consecutive faults", requestAddress);
            await Task.Delay(TimeSpan.FromMinutes(30));
            _stateMachine.Fire(TransportTrigger.Start);
        }
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}