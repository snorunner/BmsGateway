using System.Net.Http;
using System.Threading.Tasks;
using BmsGateway.Transport.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace BmsGateway.Transport.Tests;

public class HttpTransportTests(ITestOutputHelper outputHelper)
{
    private readonly ILogger<HttpTransport> _logger = new XunitLogger<HttpTransport>(outputHelper);

    // [Fact]
    // public async Task Start_And_Send_Get_Request_Succeeds()
    // {
    //     _logger.LogInformation("Starting transport test...");

    //     using var transport = new HttpTransport(_logger);
    //     await transport.StartAsync();

    //     using var request = new HttpRequestMessage(HttpMethod.Get, "https://httpbin.org/get");
    //     var result = await transport.SendAsync(request);

    //     Assert.True(result.IsSuccess);

    //     await transport.StopAsync();
    //     _logger.LogInformation("Transport test completed successfully.");
    // }
}

// Simple adapter to bridge Microsoft.Extensions.Logging to xUnit's test output
internal sealed class XunitLogger<T>(ITestOutputHelper output) : ILogger<T>
{
    private readonly ITestOutputHelper _output = output;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _output.WriteLine($"[{logLevel}] {typeof(T).Name}: {formatter(state, exception)}");
        if (exception != null)
        {
            _output.WriteLine(exception.ToString());
        }
    }
}