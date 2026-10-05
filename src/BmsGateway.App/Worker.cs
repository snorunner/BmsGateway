using BmsGateway.Cloud.Abstractions;
using BmsGateway.Transport.Http;

namespace BmsGateway.App;

public class Worker(
    ICloudEdgeDevice cloudEdgeDevice,
    IHttpClientFactory clientFactory,
    ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await cloudEdgeDevice.ConnectAsync(stoppingToken);

        // Let's test a dummy transport pointing to a failing local endpoint name (e.g. "127.0.0.1")
        // Make sure "127.0.0.1" or a test name is registered via AddTransports() in Program.cs
        var testTransport = new HttpTransport(
            clientFactory,
            httpClientName: "127.0.0.1",
            requestDelay: 5,
            breakDelay: 5,
            logger: null);

        await testTransport.StartAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Triggering test request to 127.0.0.1 to observe Polly retry and circuit breaker behavior...");

            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, string.Empty);

                // This will fail instantly, triggering your exponential backoff retries and logs!
                var result = await testTransport.SendAsync(request, stoppingToken);

                if (result.IsSuccess)
                {
                    logger.LogInformation("Request succeeded unexpectedly!");
                }
                else
                {
                    // logger.LogWarning("Request failed as expected: {Message}", result.Message);
                    logger.LogWarning("Request failed as we wanted");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Exception caught during test transport execution.");
            }

            // Wait 15 seconds before trying again so we can watch the circuit breaker states
            await Task.Delay(15000, stoppingToken);
        }

        await testTransport.StopAsync(stoppingToken);
    }
}