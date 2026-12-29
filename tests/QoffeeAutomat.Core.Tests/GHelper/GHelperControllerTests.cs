using System.Text;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.GHelper;

namespace QoffeeAutomat.Core.Tests.GHelper;

/// <summary>Finding, stopping, changing and starting G-Helper (<see cref="GHelperController"/>, D-058, T728) against a fake Windows.</summary>
[Trait("Category", "GHelper")]
public sealed class GHelperControllerTests
{
    private const string Exe = @"C:\Tools\GHelper\GHelper.exe";
    private const string PortableConfig = @"C:\Tools\GHelper\config.json";

    private readonly FakeNative _native = new();
    private readonly GHelperController _controller;

    public GHelperControllerTests()
    {
        _controller = new GHelperController(_native);
        _native.Files[Exe] = [];
        _native.Files[_native.UserConfigPath] = Encoding.UTF8.GetBytes("""{ "charge_limit": 100, "ui_mode": "dark" }""");
    }

    [Fact]
    public void Nothing_is_found_on_a_PC_without_G_Helper()
    {
        GHelperReading reading = _controller.Query(null, null);

        Assert.False(reading.Installed);
        Assert.NotNull(reading.Error);
        Assert.Null(reading.Config);
        Assert.False(_controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null).Success);
        Assert.Empty(_native.Calls);
    }

    [Fact]
    public void The_running_program_is_found_with_the_configuration_of_the_user()
    {
        _native.Run(Exe);

        GHelperReading reading = _controller.Query(null, null);

        Assert.True(reading.Installed);
        Assert.Equal(GHelperSources.Process, reading.Source);
        Assert.Equal(_native.Processes[0].Id, reading.ProcessId);
        Assert.Equal(_native.UserConfigPath, reading.ConfigPath);
        Assert.Equal(100, reading.Config!["charge_limit"].GetInt32());
        Assert.Null(reading.Error);
    }

    [Fact]
    public void The_startup_task_finds_a_program_that_does_not_run()
    {
        _native.TaskExe = Exe;

        GHelperReading reading = _controller.Query(null, null);

        Assert.Equal((true, GHelperSources.Task, null), (reading.Installed, reading.Source, reading.ProcessId));

        // A task that starts something else is no G-Helper.
        _native.TaskExe = @"C:\Tools\Evil.exe";
        Assert.False(_controller.Query(null, null).Installed);
    }

    [Fact]
    public void A_configuration_next_to_the_program_wins()
    {
        _native.Run(Exe);
        _native.Files[PortableConfig] = Encoding.UTF8.GetBytes("""{ "charge_limit": 60 }""");

        GHelperReading reading = _controller.Query(null, null);

        Assert.Equal(PortableConfig, reading.ConfigPath);
        Assert.Equal(60, reading.Config!["charge_limit"].GetInt32());
    }

    [Fact]
    public void Paths_from_the_settings_win_and_are_checked()
    {
        _native.Files[@"D:\Portable\my.json"] = Encoding.UTF8.GetBytes("{}");

        GHelperReading reading = _controller.Query(Exe, @"D:\Portable\my.json");
        Assert.Equal((GHelperSources.Settings, Exe, @"D:\Portable\my.json"), (reading.Source, reading.ExePath, reading.ConfigPath));

        Assert.False(_controller.Query(@"C:\Windows\System32\cmd.exe", null).Installed);
        Assert.False(_controller.Query(@"C:\Missing\GHelper.exe", null).Installed);
        Assert.NotNull(_controller.Query(Exe, @"C:\Windows\win.ini").Error);
    }

    [Fact]
    public void Apply_stops_merges_and_starts_in_this_order()
    {
        _native.Run(Exe);
        _native.TaskExe = Exe;

        // G-Helper writes its last changes while it ends; they must survive.
        _native.OnExit = () => _native.Files[_native.UserConfigPath] = Encoding.UTF8.GetBytes("""{ "charge_limit": 100, "ui_mode": "light" }""");

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(["signal", "reset", "write", "task"], _native.Calls);
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> written = GHelperConfigFile.Parse(_native.Files[_native.UserConfigPath]);
        Assert.Equal(80, written["charge_limit"].GetInt32());
        Assert.Equal("light", written["ui_mode"].GetString());
        Assert.Single(_native.Processes);
    }

    [Fact]
    public void An_older_version_without_the_exit_event_is_killed_and_started_directly()
    {
        _native.Run(Exe);
        _native.HasExitEvent = false;

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(["signal", "kill", "write", "start " + Exe], _native.Calls);
    }

    [Fact]
    public void A_task_of_another_copy_is_not_used_to_start()
    {
        _native.Run(Exe);
        _native.TaskExe = @"C:\Old\GHelper.exe";

        Assert.True(_controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null).Success);

        Assert.DoesNotContain("task", _native.Calls);
        Assert.Contains("start " + Exe, _native.Calls);
    }

    [Fact]
    public void An_elevated_program_is_reported_and_nothing_is_changed()
    {
        _native.Run(Exe);
        _native.HasExitEvent = false;
        _native.Elevated = true;

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.False(outcome.Success);
        Assert.Equal(ErrorCodes.ElevationUnavailable, outcome.ErrorCode);
        Assert.Equal([_native.Processes[0].Id], outcome.BlockedProcessIds);
        Assert.DoesNotContain("write", _native.Calls);
    }

    [Fact]
    public void A_broken_configuration_is_left_alone_and_the_program_keeps_running()
    {
        _native.Run(Exe);
        _native.Files[_native.UserConfigPath] = "{ broken"u8.ToArray();

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.False(outcome.Success);
        Assert.Empty(_native.Calls);
        Assert.Single(_native.Processes);
    }

    [Fact]
    public void The_program_is_started_again_when_writing_fails()
    {
        _native.Run(Exe);
        _native.WriteFailure = new UnauthorizedAccessException("Access denied.");

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.False(outcome.Success);
        Assert.Contains("Access denied.", outcome.Message, StringComparison.Ordinal);
        Assert.Single(_native.Processes);
    }

    [Fact]
    public void A_program_that_does_not_come_back_is_a_failure()
    {
        _native.Run(Exe);
        _native.Starts = false;

        GHelperWriteOutcome outcome = _controller.Apply(GHelperConfigTests.Json("""{ "charge_limit": 80 }"""), null, null);

        Assert.False(outcome.Success);
        Assert.Contains("did not start again", outcome.Message, StringComparison.Ordinal);
    }

    private sealed class FakeNative : IGHelperNative
    {
        private int _nextId = 100;

        public string UserConfigPath => @"C:\Users\me\AppData\Roaming\GHelper\config.json";

        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<GHelperProcess> Processes { get; } = [];

        public List<string> Calls { get; } = [];

        public string? TaskExe { get; set; }

        public bool HasExitEvent { get; set; } = true;

        public bool Elevated { get; set; }

        public bool Starts { get; set; } = true;

        public Exception? WriteFailure { get; set; }

        public Action? OnExit { get; set; }

        public void Run(string exe) => Processes.Add(new GHelperProcess(_nextId++, exe));

        public IReadOnlyList<GHelperProcess> FindProcesses() => [.. Processes];

        public string? FindStartupTaskExe() => TaskExe;

        public bool FileExists(string path) => Files.ContainsKey(path);

        public byte[]? ReadFile(string path) => Files.GetValueOrDefault(path);

        public void WriteFile(string path, byte[] content)
        {
            Calls.Add("write");
            if (WriteFailure is not null)
            {
                throw WriteFailure;
            }

            Files[path] = content;
        }

        public bool SignalExit()
        {
            Calls.Add("signal");
            if (!HasExitEvent)
            {
                return false;
            }

            OnExit?.Invoke();
            Processes.Clear();
            return true;
        }

        public void ResetExit() => Calls.Add("reset");

        public bool Kill(int processId)
        {
            Calls.Add("kill");
            return !Elevated && Processes.RemoveAll(process => process.Id == processId) > 0;
        }

        public bool WaitForExit(TimeSpan timeout) => Processes.Count == 0;

        public bool RunStartupTask()
        {
            Calls.Add("task");
            StartNow(TaskExe!);
            return true;
        }

        public void StartProgram(string exePath)
        {
            Calls.Add("start " + exePath);
            StartNow(exePath);
        }

        public bool WaitForStart(TimeSpan timeout) => Processes.Count > 0;

        private void StartNow(string exe)
        {
            if (Starts)
            {
                Run(exe);
            }
        }
    }
}
