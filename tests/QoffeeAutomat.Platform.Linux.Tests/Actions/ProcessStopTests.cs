using System.Text.Json.Nodes;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Linux.Actions;

namespace QoffeeAutomat.Platform.Linux.Tests.Actions;

/// <summary>Unit tests for the Linux <c>process.stop</c> built-in action (D-052, T721).</summary>
public sealed class ProcessStopTests
{
    [Fact]
    public async Task Stops_matching_process_and_returns_structured_json()
    {
        var processes = new FakeUserProcesses { Count = 2 };
        var actions = new LinuxUserActions(new ScriptedRunner(), new RecordingProgramLauncher(), processes);

        ExecutionResult result = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            Vars.Of(
                (ProcessStopSpec.ProcessName, "firefox.exe"),
                (ProcessStopSpec.StopMode, AppStopModes.GracefulThenKill),
                (ProcessStopSpec.TimeoutSeconds, 7L)),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        var call = Assert.Single(processes.Stopped);
        Assert.Equal("firefox", call.Name);
        Assert.Equal(AppStopModes.GracefulThenKill, call.StopMode);
        Assert.Equal(TimeSpan.FromSeconds(7), call.Timeout);

        JsonNode json = JsonNode.Parse(result.StandardOutput)!;
        Assert.Equal(2, json["stopped"]!.GetValue<int>());
        Assert.Equal(2, json["graceful"]!.GetValue<int>());
        Assert.Equal(0, json["remaining"]!.GetValue<int>());
    }

    [Fact]
    public async Task Rejects_path_in_process_name_or_invalid_mode()
    {
        var actions = new LinuxUserActions(new ScriptedRunner(), new RecordingProgramLauncher(), new FakeUserProcesses());

        ExecutionResult path = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            Vars.Of((ProcessStopSpec.ProcessName, "/usr/bin/firefox")),
            CancellationToken.None);
        Assert.Equal(ErrorCodes.InvalidVars, path.ErrorCode);

        ExecutionResult mode = await actions.ExecuteAsync(
            ProcessStopSpec.ActionName,
            Vars.Of((ProcessStopSpec.ProcessName, "firefox"), (ProcessStopSpec.StopMode, "bogus")),
            CancellationToken.None);
        Assert.Equal(ErrorCodes.InvalidVars, mode.ErrorCode);
    }
}
