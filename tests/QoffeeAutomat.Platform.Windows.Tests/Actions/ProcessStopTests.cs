using System.Text.Json.Nodes;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.SessionHost.Actions;

namespace QoffeeAutomat.Platform.Windows.Tests.Actions;

/// <summary>Unit tests for the Windows SessionHost <c>process.stop</c> built-in action (D-052, T721).</summary>
public sealed class ProcessStopTests
{
    [Fact]
    public async Task Stops_matching_processes_strips_exe_and_skips_self()
    {
        var processes = new FakeProcessControl();
        processes.Add("notepad", 101, 202, processes.CurrentProcessId);
        var actions = new UserBuiltinActions(new FakeDesktopNativeApi(), new FakeAudioEndpoint(), processes);

        ExecutionResult result = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ProcessStopSpec.ProcessName] = "notepad.exe",
                [ProcessStopSpec.StopMode] = AppStopModes.GracefulThenKill,
                [ProcessStopSpec.TimeoutSeconds] = 5L,
            },
            CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal([101, 202], processes.Ended);
        JsonNode json = JsonNode.Parse(result.StandardOutput)!;
        Assert.Equal("notepad", json["processName"]!.GetValue<string>());
        Assert.Equal(2, json["matched"]!.GetValue<int>());
        Assert.Equal(2, json["stopped"]!.GetValue<int>());
        Assert.Equal(2, json["graceful"]!.GetValue<int>());
        Assert.Equal(0, json["killed"]!.GetValue<int>());
    }

    [Fact]
    public async Task Kill_mode_records_killed_count_and_stubborn_process_reports_remaining()
    {
        var processes = new FakeProcessControl();
        processes.Add("game", 10, 20);
        processes.Stubborn[20] = "Access denied";
        var actions = new UserBuiltinActions(new FakeDesktopNativeApi(), new FakeAudioEndpoint(), processes);

        ExecutionResult result = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ProcessStopSpec.ProcessName] = "game",
                [ProcessStopSpec.StopMode] = AppStopModes.Kill,
                [ProcessStopSpec.TimeoutSeconds] = 3L,
            },
            CancellationToken.None);

        Assert.False(result.Succeeded);
        JsonNode json = JsonNode.Parse(result.StandardOutput)!;
        Assert.Equal(1, json["killed"]!.GetValue<int>());
        Assert.Equal(1, json["remaining"]!.GetValue<int>());
        Assert.Contains("Access denied", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_stop_mode_or_timeout_returns_invalid_vars()
    {
        var actions = new UserBuiltinActions(new FakeDesktopNativeApi(), new FakeAudioEndpoint(), new FakeProcessControl());

        ExecutionResult badMode = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ProcessStopSpec.ProcessName] = "notepad",
                [ProcessStopSpec.StopMode] = "invalid",
            },
            CancellationToken.None);
        Assert.Equal(ErrorCodes.InvalidVars, badMode.ErrorCode);

        ExecutionResult badTimeout = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [ProcessStopSpec.ProcessName] = "notepad",
                [ProcessStopSpec.TimeoutSeconds] = 99L,
            },
            CancellationToken.None);
        Assert.Equal(ErrorCodes.InvalidVars, badTimeout.ErrorCode);
    }
}
