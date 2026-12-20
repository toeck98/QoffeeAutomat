using System.Text.Json;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Apps;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Events;
using QoffeeAutomat.Core.Execution;
using QoffeeAutomat.Core.History;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Core.Metrics;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Core.Validation;
using QoffeeAutomat.Platform.Simulated;
using LinkManifest = QoffeeAutomat.Contracts.Link.Manifest;

namespace QoffeeAutomat.Core.Tests.Apps;

/// <summary>Core tests for managed applications (<see cref="AppEngine"/>, <see cref="AppMetricProvider"/>, <see cref="AppCommands"/>, D-052, T721).</summary>
[Trait("Category", "Apps")]
public sealed class AppEngineTests : IDisposable
{
    private readonly string _directory;
    private readonly SimulatedClock _clock = new();
    private readonly SimulatedPlatform _platform;
    private readonly ConfigStore _config;
    private readonly AppEngine _apps;
    private readonly AppMetricProvider _appMetrics;
    private readonly CommandRegistry _registry;
    private readonly CommandEngine _commands;
    private readonly MetricEngine _metrics;
    private readonly ManifestService _manifest;

    public AppEngineTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "qa-apps-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);

        _platform = new SimulatedPlatform(_clock);
        _config = new ConfigStore(
            new ConfigStoreOptions
            {
                ConfigDirectory = Path.Combine(_directory, "config"),
                ScriptsDirectory = Path.Combine(_directory, "scripts"),
            },
            _clock);
        _apps = new AppEngine(_config, _platform.Processes, _platform.Actions);
        _appMetrics = new AppMetricProvider(_apps, _platform.Processes);
        _registry = new CommandRegistry(_config);

        var launcher = new RoutingProcessLauncher(new ProcessRunner(_clock), _platform.Session, _platform.ElevatedLauncher);
        var history = new InMemoryRunHistory();
        var events = new EventBus(_clock);
        _commands = new CommandEngine(
            _registry,
            [new ProcessActionHandler(), new BuiltinActionHandler(_platform.Actions, _platform.Session)],
            launcher,
            history,
            events,
            _clock,
            session: _platform.Session,
            apps: _apps);
        _metrics = new MetricEngine(_config, [_platform.Metrics, _appMetrics], _clock, session: _platform.Session);
        _manifest = new ManifestService(
            _registry,
            _metrics,
            () => new AgentInfo("sim-id", "SimPC", "1.0.0", "simulated", "x64", "SIM-PC", []),
            config: _config);
        _apps.Start();
        _metrics.Start();
    }

    public void Dispose()
    {
        _commands.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _metrics.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _manifest.Dispose();
        _registry.Dispose();
        _appMetrics.Dispose();
        _apps.Dispose();
        _config.Dispose();
        _platform.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void Validator_accepts_valid_app_and_rejects_invalid_fields()
    {
        ValidationResult valid = DocumentValidator.ValidateApp(SampleApp("spotify"));
        Assert.True(valid.IsValid);

        ValidationResult bad = DocumentValidator.ValidateApp(new AppDocument(
            DocumentSchema.CurrentVersion,
            "Invalid-Id",
            string.Empty,
            Enabled: true,
            ExposeToHa: true,
            Executable: string.Empty,
            ProcessName: "bad/name",
            RunAs: RunAsValues.System,
            StopMode: "explode",
            StopTimeoutSeconds: 120));

        Assert.False(bad.IsValid);
        Assert.Contains(bad.Errors, e => e.Path == "/id");
        Assert.Contains(bad.Errors, e => e.Path == "/name");
        Assert.Contains(bad.Errors, e => e.Path == "/executable");
        Assert.Contains(bad.Errors, e => e.Path == "/processName");
        Assert.Contains(bad.Errors, e => e.Path == "/runAs");
        Assert.Contains(bad.Errors, e => e.Path == "/stopMode");
        Assert.Contains(bad.Errors, e => e.Path == "/stopTimeoutSeconds");
    }

    [Fact]
    public async Task Enabled_exposed_app_appears_in_manifest_as_switch_bound_to_running_metric()
    {
        await _config.Local.SaveAsync(SampleApp("spotify"), expectedRevision: 0, CancellationToken.None);

        LinkManifest manifest = await WaitForManifestAsync(m =>
            m.Commands.Any(c => c.Id == "app_spotify") && m.Metrics.Any(metric => metric.Id == "app.spotify.running"));
        CommandDescriptor command = Assert.Single(manifest.Commands, c => c.Id == "app_spotify");
        Assert.Equal("Spotify", command.Name);
        Assert.NotNull(command.Control);
        Assert.Equal(HaControlTypes.Switch, command.Control.Type);
        Assert.Equal(AppNames.Variable, command.Control.Var);
        Assert.Equal("app.spotify.running", command.Control.StateMetric);

        VariableDescriptor variable = Assert.Single(command.Vars!);
        Assert.Equal(AppNames.Variable, variable.Name);
        Assert.Equal(ParameterTypes.Flag, variable.Type);
        Assert.True(variable.Required);

        MetricDescriptor metric = Assert.Single(manifest.Metrics, m => m.Id == "app.spotify.running");
        Assert.Equal("binary_sensor", metric.Kind);
        Assert.Equal("bool", metric.ValueType);
        Assert.Equal("running", metric.DeviceClass);
        Assert.Equal(5, metric.IntervalSeconds);
    }

    [Fact]
    public async Task Enabled_app_without_dedicated_switch_is_announced_with_control_none_and_state_metric()
    {
        await _config.Local.SaveAsync(SampleApp("quiet_app", enabled: true, exposeToHa: false), 0, CancellationToken.None);

        LinkManifest manifest = await WaitForManifestAsync(m =>
            m.Commands.Any(c => c.Id == "app_quiet_app") && m.Metrics.Any(metric => metric.Id == "app.quiet_app.running"));

        CommandDescriptor command = Assert.Single(manifest.Commands, c => c.Id == "app_quiet_app");
        Assert.Equal("Quiet_app", command.Name);
        Assert.NotNull(command.Control);
        Assert.Equal(HaControlTypes.None, command.Control.Type);
        Assert.Null(command.Control.Var);
        Assert.Equal("app.quiet_app.running", command.Control.StateMetric);

        VariableDescriptor variable = Assert.Single(command.Vars!);
        Assert.Equal(AppNames.Variable, variable.Name);
        Assert.True(variable.Required);

        MetricDescriptor metric = Assert.Single(manifest.Metrics, m => m.Id == "app.quiet_app.running");
        Assert.Equal("binary_sensor", metric.Kind);
        Assert.Equal("bool", metric.ValueType);
    }

    [Fact]
    public async Task Exposed_and_unexposed_apps_are_announced_side_by_side_with_different_controls()
    {
        await _config.Local.SaveAsync(SampleApp("with_switch", exposeToHa: true), 0, CancellationToken.None);
        await _config.Local.SaveAsync(SampleApp("without_switch", exposeToHa: false), 0, CancellationToken.None);

        LinkManifest manifest = await WaitForManifestAsync(m =>
            m.Commands.Any(c => c.Id == "app_with_switch") && m.Commands.Any(c => c.Id == "app_without_switch"));

        Assert.Equal(HaControlTypes.Switch, Assert.Single(manifest.Commands, c => c.Id == "app_with_switch").Control?.Type);
        Assert.Equal(HaControlTypes.None, Assert.Single(manifest.Commands, c => c.Id == "app_without_switch").Control?.Type);
    }

    [Fact]
    public async Task Disabled_app_is_hidden_from_manifest_whether_or_not_it_is_exposed()
    {
        await _config.Local.SaveAsync(SampleApp("disabled_app", enabled: false, exposeToHa: true), 0, CancellationToken.None);
        await _config.Local.SaveAsync(SampleApp("disabled_quiet", enabled: false, exposeToHa: false), 0, CancellationToken.None);
        await _config.Local.SaveAsync(SampleApp("visible_app", enabled: true, exposeToHa: false), 0, CancellationToken.None);

        // Wait for the enabled app so the disabled ones had every chance to show up.
        LinkManifest manifest = await WaitForManifestAsync(m => m.Commands.Any(c => c.Id == "app_visible_app"));
        Assert.DoesNotContain(manifest.Commands, c => c.Id is "app_disabled_app" or "app_disabled_quiet");
        Assert.DoesNotContain(manifest.Metrics, m => m.Id is "app.disabled_app.running" or "app.disabled_quiet.running");
    }

    [Fact]
    public async Task Switch_command_starts_and_stops_idempotently_and_raises_state_changed()
    {
        await _config.Local.SaveAsync(SampleApp("notepad", executable: @"C:\Windows\System32\notepad.exe", args: ["notes.txt"]), 0, CancellationToken.None);
        var refreshes = new List<string>();
        _apps.StateChanged += (_, e) => refreshes.Add(e.MetricId);

        // Initially stopped.
        IReadOnlyDictionary<string, object?> initial = await _appMetrics.SampleAsync(["app.notepad.running"], CancellationToken.None);
        Assert.Equal(false, initial["app.notepad.running"]);

        // Turn ON -> launches once.
        RunResult start1 = await _commands.RunAsync(new RunRequest("app_notepad", BoolVar(true)));
        Assert.True(start1.Succeeded, start1.StandardError);
        Assert.Single(_platform.Session.Runs);
        Assert.Equal(["notes.txt"], _platform.Session.Runs[0].Arguments);
        Assert.True(_platform.Processes.IsRunning("notepad"));
        Assert.Contains("app.notepad.running", refreshes);

        IReadOnlyDictionary<string, object?> afterStart = await _appMetrics.SampleAsync(["app.notepad.running"], CancellationToken.None);
        Assert.Equal(true, afterStart["app.notepad.running"]);

        // Turn ON again -> idempotent, does not launch a second time.
        RunResult start2 = await _commands.RunAsync(new RunRequest("app_notepad", BoolVar(true)));
        Assert.True(start2.Succeeded);
        Assert.Single(_platform.Session.Runs);

        // Turn OFF -> stops cleanly.
        refreshes.Clear();
        RunResult stop1 = await _commands.RunAsync(new RunRequest("app_notepad", BoolVar(false)));
        Assert.True(stop1.Succeeded, stop1.StandardError);
        Assert.False(_platform.Processes.IsRunning("notepad"));
        Assert.Contains("app.notepad.running", refreshes);
        Assert.Contains("\"stopped\":1", stop1.StandardOutput, StringComparison.Ordinal);

        IReadOnlyDictionary<string, object?> afterStop = await _appMetrics.SampleAsync(["app.notepad.running"], CancellationToken.None);
        Assert.Equal(false, afterStop["app.notepad.running"]);

        // Turn OFF again -> idempotent.
        RunResult stop2 = await _commands.RunAsync(new RunRequest("app_notepad", BoolVar(false)));
        Assert.True(stop2.Succeeded);
    }

    [Fact]
    public async Task Quoted_executable_path_is_launched_unquoted_and_detected_and_stopped()
    {
        await _config.Local.SaveAsync(
            SampleApp("spotify", executable: "\"C:\\Program Files\\Spotify\\Spotify.exe\""), 0, CancellationToken.None);

        RunResult start = await _commands.RunAsync(new RunRequest("app_spotify", BoolVar(true)));
        Assert.True(start.Succeeded, start.StandardError);
        Assert.Equal(@"C:\Program Files\Spotify\Spotify.exe", Assert.Single(_platform.Session.Runs).FileName);
        Assert.True(_platform.Processes.IsRunning("Spotify"));

        AppDocument app = _apps.Find("spotify")!;
        Assert.Equal("Spotify", _apps.GetState(app).EffectiveProcessName);
        Assert.True(_apps.IsRunning(app));

        RunResult stop = await _commands.RunAsync(new RunRequest("app_spotify", BoolVar(false)));
        Assert.True(stop.Succeeded, stop.StandardError);
        Assert.False(_platform.Processes.IsRunning("Spotify"));
        Assert.False(_apps.IsRunning(app));
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("NOTEPAD.EXE")]
    [InlineData("\"notepad.exe\"")]
    [InlineData("'notepad.exe'")]
    public async Task Process_name_with_exe_or_quotes_matches_and_stops_the_running_process(string processName)
    {
        AppDocument app = SampleApp("editor", executable: @"C:\Tools\launcher.exe") with { ProcessName = processName };
        await _config.Local.SaveAsync(app, 0, CancellationToken.None);
        _platform.Processes.MarkStarted("notepad");

        Assert.True(_apps.IsRunning(_apps.Find("editor")!));

        RunResult stop = await _commands.RunAsync(new RunRequest("app_editor", BoolVar(false)));
        Assert.True(stop.Succeeded, stop.StandardError);
        Assert.False(_platform.Processes.IsRunning("notepad"));
    }

    [Fact]
    public void Running_process_names_are_distinct_sorted_and_without_exe()
    {
        _platform.Processes.MarkStarted("zeta");
        _platform.Processes.MarkStarted(@"C:\Apps\Alpha.exe");
        _platform.Processes.MarkStarted("beta");

        IReadOnlyList<string> names = _apps.ListRunningProcessNames();

        Assert.Equal(["Alpha", "beta", "zeta"], names);
    }

    [Fact]
    public void Validator_accepts_quoted_executable_and_exe_process_name()
    {
        AppDocument app = SampleApp("quoted", executable: "\"C:\\Program Files\\App\\App.exe\"") with { ProcessName = "App.exe" };

        Assert.True(DocumentValidator.ValidateApp(app).IsValid);
    }

    [Fact]
    public async Task Elevated_app_launches_through_elevated_launcher()
    {
        await _config.Local.SaveAsync(SampleApp("admin_tool", executable: @"C:\Tools\admin.exe", runAs: RunAsValues.UserElevated), 0, CancellationToken.None);

        RunResult start = await _commands.RunAsync(new RunRequest("app_admin_tool", BoolVar(true)));
        Assert.True(start.Succeeded, start.StandardError);
        Assert.Single(_platform.ElevatedLauncher.Launches);
        Assert.True(_platform.Processes.IsRunning("admin"));
    }

    [Fact]
    public async Task Stored_command_cannot_shadow_an_existing_app_command()
    {
        await _config.Local.SaveAsync(SampleApp("spotify"), 0, CancellationToken.None);

        var shadow = new CommandDocument(
            DocumentSchema.CommandVersion,
            "app_spotify",
            "Shadow",
            Enabled: true,
            ExposeToHa: true,
            RunAsValues.System,
            new BuiltinAction("sim.echo"));
        SaveResult<CommandDocument> saved = await _config.Local.SaveAsync(shadow, expectedRevision: 0, CancellationToken.None);
        Assert.Equal(ChangeStatus.Invalid, saved.Status);
        Assert.Contains(saved.Errors, e => e.Code == ValidationCodes.Conflict);
    }

    [Fact]
    public async Task After_a_restart_the_running_metric_of_an_app_loaded_from_disk_is_in_the_catalog_and_live_at_once()
    {
        var options = new ConfigStoreOptions
        {
            ConfigDirectory = Path.Combine(_directory, "restart", "config"),
            ScriptsDirectory = Path.Combine(_directory, "restart", "scripts"),
        };

        // The previous run of the agent saved config/apps/spotify.json.
        using (var previous = new ConfigStore(options, _clock))
        {
            await previous.LoadAsync(CancellationToken.None);
            Assert.True((await previous.Local.SaveAsync(SampleApp("spotify"), expectedRevision: 0, CancellationToken.None)).IsApplied);
        }

        Assert.True(File.Exists(Path.Combine(options.ConfigDirectory, "apps", "spotify.json")));

        // The order of the DI container: the engines exist before ConfigLoadService loads the files, and loading raises no change events.
        using var config = new ConfigStore(options, _clock);
        using var apps = new AppEngine(config, _platform.Processes, _platform.Actions);
        using var appMetrics = new AppMetricProvider(apps, _platform.Processes);
        await using var metrics = new MetricEngine(config, [appMetrics], _clock);
        Assert.DoesNotContain(metrics.Catalog, entry => entry.Id == "app.spotify.running");

        // ConfigLoadService, then EngineStartService.
        await config.LoadAsync(CancellationToken.None);
        apps.Start();
        metrics.Start();

        Assert.Contains(metrics.Catalog, entry => entry.Id == "app.spotify.running");
        Assert.Equal(["spotify"], apps.Apps.Select(app => app.Id));

        _platform.Processes.MarkStarted("Spotify");
        using MetricSubscription subscription = metrics.Subscribe(MetricSelection.From(["app.spotify.running"]));
        await WaitForValueAsync(subscription, "app.spotify.running", true);
    }

    [Fact]
    public async Task Editing_the_process_name_of_an_app_updates_its_running_metric_without_waiting_for_the_next_poll()
    {
        AppMetricRefresh.Connect(_apps, _metrics);
        SaveResult<AppDocument> created = await _config.Local.SaveAsync(
            SampleApp("editor", executable: @"C:\Tools\launcher.exe"), expectedRevision: 0, CancellationToken.None);
        Assert.True(created.IsApplied);
        await WaitUntilAsync(() => _metrics.Catalog.Any(entry => entry.Id == "app.editor.running"));
        _platform.Processes.MarkStarted("notepad");

        using MetricSubscription subscription = _metrics.Subscribe(MetricSelection.From(["app.editor.running"]));
        await WaitForValueAsync(subscription, "app.editor.running", false);

        // The fake clock stands still, so the 5 s poll never comes: only the refresh that the edit asks for samples the new state.
        // The engine publishes it at once; the subscription would only deliver it when its 1 s flush window opens, which a
        // frozen clock never does, so the test reads the published value of the engine instead of waiting for an update.
        DateTimeOffset before = _clock.GetUtcNow();
        AppDocument edited = created.Document! with { ProcessName = "notepad" };
        Assert.True((await _config.Local.SaveAsync(edited, created.Document!.Revision ?? 1, CancellationToken.None)).IsApplied);

        await WaitUntilAsync(() => _metrics.TryGetCurrentValue("app.editor.running", out object? value) && Equals(value, true));
        Assert.Equal(before, _clock.GetUtcNow());
    }

    /// <summary>Reads the updates of a subscription until the metric has the expected value; fails after five seconds.</summary>
    private static async Task WaitForValueAsync(MetricSubscription subscription, string metricId, object expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            MetricUpdate update = await subscription.Updates.ReadAsync(timeout.Token);
            if (update.Values.TryGetValue(metricId, out object? value) && Equals(value, expected))
            {
                return;
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not become true in time.");
            await Task.Delay(15);
        }
    }

    private async Task<LinkManifest> WaitForManifestAsync(Func<LinkManifest, bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            LinkManifest current = _manifest.Current;
            if (predicate(current))
            {
                return current;
            }

            await Task.Delay(15);
        }

        return _manifest.Current;
    }

    private static AppDocument SampleApp(
        string id,
        bool enabled = true,
        bool exposeToHa = true,
        string executable = @"C:\Apps\Spotify\Spotify.exe",
        IReadOnlyList<string>? args = null,
        string runAs = RunAsValues.User)
    {
        return new AppDocument(
            DocumentSchema.CurrentVersion,
            id,
            char.ToUpperInvariant(id[0]) + id[1..],
            enabled,
            exposeToHa,
            executable,
            Args: args,
            RunAs: runAs);
    }

    private static Dictionary<string, JsonElement> BoolVar(bool value)
    {
        using JsonDocument doc = JsonDocument.Parse(value ? "true" : "false");
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [AppNames.Variable] = doc.RootElement.Clone(),
        };
    }

    private sealed class InMemoryRunHistory : IRunHistory
    {
        public Task AddAsync(RunRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<RunRecord?> GetAsync(string runId, CancellationToken cancellationToken = default) => Task.FromResult<RunRecord?>(null);

        public Task<IReadOnlyList<RunRecord>> QueryAsync(RunQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RunRecord>>([]);

        public Task<int> PruneAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }
}
