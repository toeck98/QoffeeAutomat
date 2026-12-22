using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Linux.Actions;
using QoffeeAutomat.Platform.Linux.Service;

namespace QoffeeAutomat.Platform.Linux.Tests.Actions;

/// <summary>The Linux <c>audio.toggle_mute</c> (PLAN.md S11, S17, D-055): the audio server inverts the state itself, PipeWire first.</summary>
[Trait("Category", "Actions")]
public sealed class ToggleMuteTests
{
    [Fact]
    public async Task Toggle_mute_asks_pipewire_to_toggle_the_default_output()
    {
        var runner = new ScriptedRunner();
        var actions = new LinuxUserActions(runner, new RecordingProgramLauncher(), new FakeUserProcesses());

        ExecutionResult result = await actions.ExecuteAsync(ToggleMuteSpec.ActionName, Vars.Of(), CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        (string program, string[] arguments) = Assert.Single(runner.Calls);
        Assert.Equal("wpctl", program);
        Assert.Equal(["set-mute", "@DEFAULT_AUDIO_SINK@", "toggle"], arguments);
    }

    [Fact]
    public async Task Without_pipewire_toggle_mute_uses_pulseaudio()
    {
        var runner = new ScriptedRunner { Answer = (program, _) => program == "wpctl" ? null : new CommandResult(0, string.Empty, string.Empty) };
        var actions = new LinuxUserActions(runner, new RecordingProgramLauncher(), new FakeUserProcesses());

        ExecutionResult result = await actions.ExecuteAsync(ToggleMuteSpec.ActionName, Vars.Of(), CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal(["wpctl", "pactl"], runner.Programs);
        Assert.Equal(["set-sink-mute", "@DEFAULT_SINK@", "toggle"], runner.Calls[1].Arguments);
    }

    [Fact]
    public async Task Without_an_audio_tool_toggle_mute_is_unsupported_and_says_what_to_install()
    {
        var runner = new ScriptedRunner { Answer = (_, _) => null };
        var actions = new LinuxUserActions(runner, new RecordingProgramLauncher(), new FakeUserProcesses());

        ExecutionResult result = await actions.ExecuteAsync(ToggleMuteSpec.ActionName, Vars.Of(), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("wpctl", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public void Toggle_mute_is_a_user_action_of_the_helper_with_the_windows_descriptor()
    {
        BuiltinActionDescriptor? linux = LinuxActionCatalog.Find(ToggleMuteSpec.ActionName);

        Assert.NotNull(linux);
        Assert.Equal(RunAsValues.User, linux.RunAs);
        Assert.Equal(ToggleMuteSpec.ActionTitle, linux.Title);
        Assert.Empty(linux.Parameters);
        Assert.Contains(new LinuxUserActions(new ScriptedRunner()).Actions, action => action.Name == ToggleMuteSpec.ActionName);
    }
}
