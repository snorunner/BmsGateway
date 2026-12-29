using System.Net;

namespace BmsGateway.Transport.Tests;

/// <summary>The log has to say why a request failed, in one line with the IP and the command.</summary>
public sealed class FailureReasonTests
{
    [Theory]
    [InlineData(ControllerType.E2, "E2.GetControllerList")]
    [InlineData(ControllerType.E3, "GetSessionID")]
    [InlineData(ControllerType.Danfoss, "read_sensors")]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors")]
    public async Task An_error_status_is_logged(ControllerType type, string command)
    {
        using var controller = new FakeController(type);
        controller.Statuses[command] = HttpStatusCode.UnsupportedMediaType;

        Assert.Contains("415", await GetWarningAsync(controller, command));
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetControllerList")]
    [InlineData(ControllerType.E3, "GetSessionID")]
    [InlineData(ControllerType.Danfoss, "read_sensors")]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors")]
    public async Task A_timeout_is_logged(ControllerType type, string command)
    {
        using var controller = new FakeController(type)
        {
            Hangs = c => c == command,
            Timeout = TimeSpan.FromMilliseconds(300)
        };

        Assert.Contains("Timeout", await GetWarningAsync(controller, command));
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetControllerList")]
    [InlineData(ControllerType.E3, "GetSessionID")]
    [InlineData(ControllerType.Danfoss, "read_sensors")]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors")]
    public async Task A_failed_connection_is_logged(ControllerType type, string command)
    {
        using var controller = new FakeController(type) { Fails = c => c == command };

        Assert.Contains("Offline.", await GetWarningAsync(controller, command));
    }

    [Theory]
    [InlineData(ControllerType.E2, "E2.GetControllerList")]
    [InlineData(ControllerType.E3, "GetSessionID")]
    [InlineData(ControllerType.Danfoss, "read_sensors")]
    [InlineData(ControllerType.DanfossLegacy, "read_sensors")]
    public async Task An_unreadable_answer_is_logged_with_its_start_on_one_line(ControllerType type, string command)
    {
        const string start = "Busy,\r\ntry again";
        using var controller = new FakeController(type);
        controller.Answers[command] = start + new string('x', 200 - start.Length) + "END";

        var warning = await GetWarningAsync(controller, command);

        Assert.Contains("could not be read", warning);
        Assert.EndsWith("Busy,  try again" + new string('x', 200 - start.Length), warning);
    }

    /// <summary>Other requests of the step can succeed, and then nothing else in the log shows the failure.</summary>
    [Fact]
    public async Task A_failed_request_is_logged_even_if_the_rest_of_its_step_succeeds()
    {
        using var controller = new FakeController(ControllerType.Danfoss);
        controller.AnswerTo = (command, content) =>
            command == "read_circuit" && content.Contains("circuit_id=\"2\"") ? "Busy" : null;

        Assert.Contains("Busy", await GetWarningAsync(controller, "read_circuit"));
        Assert.DoesNotContain(controller.Log.Messages, m => m.Contains("ReadCircuitAsync"));
    }

    [Theory]
    [InlineData(ControllerType.E2)]
    [InlineData(ControllerType.E3)]
    [InlineData(ControllerType.Danfoss)]
    [InlineData(ControllerType.DanfossLegacy)]
    public async Task Nothing_is_logged_as_failed_when_every_request_succeeds(ControllerType type)
    {
        using var controller = new FakeController(type);

        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(2));

        Assert.True(controller.TotalCount > 0);
        Assert.DoesNotContain(controller.Log.Messages, m => m.Contains("failed"));
    }

    /// <summary>Polls until the first request for a command has failed, and returns the warning about it.</summary>
    private static async Task<string> GetWarningAsync(FakeController controller, string command)
    {
        controller.StartPolling();
        await controller.PollAsync(TimeSpan.FromMinutes(1), until: () => Find().Any());

        var warning = Find().FirstOrDefault();
        Assert.True(warning is not null, $"No warning about {command}. Logged: {string.Join(" | ", controller.Log.Messages)}");
        Assert.Contains("192.0.2.1", warning);
        return warning;

        IEnumerable<string> Find() => controller.Log.Messages.Where(m => m.Contains($"{command} "));
    }
}
