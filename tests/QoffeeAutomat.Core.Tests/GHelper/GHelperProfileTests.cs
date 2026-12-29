using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Events;
using QoffeeAutomat.Core.Execution;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.History;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Core.Metrics;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Core.Validation;
using QoffeeAutomat.Platform.Simulated;
using LinkManifest = QoffeeAutomat.Contracts.Link.Manifest;

namespace QoffeeAutomat.Core.Tests.GHelper;

/// <summary>The G-Helper profiles (<see cref="GHelperProfileEngine"/>, its command, action and metric, D-058, T728) with the simulated G-Helper.</summary>
[Trait("Category", "GHelper")]
public sealed class GHelperProfileTests : IDisposable
{
    private readonly string _directory;
    private readonly SimulatedClock _clock = new();
    private readonly SimulatedPlatform _platform;
    private readonly ConfigStore _config;
    private readonly GHelperProfileEngine _ghelper;
    private readonly GHelperProfileMetricProvider _ghelperMetrics;
    private readonly GHelperBuiltinActions _actions;
    private readonly CommandRegistry _registry;
    private readonly CommandEngine _commands;
    private readonly MetricEngine _metrics;
    private readonly ManifestService _manifest;

    public GHelperProfileTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "qa-ghelper-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);

        _platform = new SimulatedPlatform(_clock);
        _config = new ConfigStore(Options("config"), _clock);
        _ghelper = new GHelperProfileEngine(_config, _platform.GHelper);
        _ghelperMetrics = new GHelperProfileMetricProvider(_ghelper);
        _actions = new GHelperBuiltinActions(_platform.Actions, _ghelper, _platform.GHelper);
        _registry = new CommandRegistry(_config);
        _registry.Start();
        _commands = new CommandEngine(
            _registry,
            [new BuiltinActionHandler(_actions, _platform.Session)],
            new RoutingProcessLauncher(new ProcessRunner(_clock), _platform.Session, _platform.ElevatedLauncher),
            new InMemoryRunHistory(),
            new EventBus(_clock),
            _clock,
            session: _platform.Session);
        _metrics = new MetricEngine(_config, [_platform.Metrics, _ghelperMetrics], _clock, session: _platform.Session);
        _manifest = new ManifestService(
            _registry,
            _metrics,
            () => new AgentInfo("sim-id", "SimPC", "1.0.0", "simulated", "x64", "SIM-PC", []),
            config: _config);
        _ghelper.Start();
        _metrics.Start();
    }

    public void Dispose()
    {
        _commands.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _metrics.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _manifest.Dispose();
        _registry.Dispose();
        _ghelperMetrics.Dispose();
        _ghelper.Dispose();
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
    public void Validator_accepts_valid_profiles_and_names_what_is_wrong()
    {
        Assert.True(DocumentValidator.ValidateGHelperProfile(Turbo()).IsValid);
        Assert.True(DocumentValidator.ValidateGHelperProfile(Live()).IsValid);

        ValidationResult broken = DocumentValidator.ValidateGHelperProfile(new GHelperProfileDocument(
            DocumentSchema.CurrentVersion,
            "Bad-Id",
            string.Empty,
            new GHelperProfileSettings(null, "ultimate", 20, 10, new GHelperPowerLimits(1), 9, 0, "red", 7),
            GHelperConfigTests.Json("""{ "charge_limit": 80, "list": [1], "bad\u0000key": 1 }"""),
            ApplyMode: "later"));
        string[] paths = [.. broken.Errors.Select(error => error.Path)];
        foreach (string path in new[]
        {
            "/id",
            "/name",
            "/applyMode",
            "/settings/performanceMode",
            "/settings/gpuMode",
            "/settings/chargeLimitPercent",
            "/settings/refreshRateHz",
            "/settings/powerLimits/sustainedWatts",
            "/settings/keyboardBrightness",
            "/settings/keyboardColor",
            "/settings/keyboardSpeed",
            "/extraConfig/charge_limit",
            "/extraConfig/list",
        })
        {
            Assert.Contains(path, paths);
        }

        Assert.Contains(paths, path => path.StartsWith("/extraConfig/bad", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_refuses_an_empty_profile_the_reserved_id_and_live_settings_that_need_a_restart()
    {
        Assert.Contains(
            DocumentValidator.ValidateGHelperProfile(Turbo() with { Settings = null, ExtraConfig = null }).Errors,
            error => error.Path == "/settings" && error.Code == ValidationCodes.Required);
        Assert.Contains(
            DocumentValidator.ValidateGHelperProfile(Turbo() with { Id = GHelperNames.CustomProfileValue }).Errors,
            error => error.Path == "/id");
        Assert.Contains(
            DocumentValidator.ValidateGHelperProfile(Turbo() with { ApplyMode = GHelperApplyModes.Live }).Errors,
            error => error.Path == "/applyMode" && error.Code == ValidationCodes.Conflict);
        Assert.Contains(
            DocumentValidator.ValidateGHelperProfile(Live() with { Settings = new GHelperProfileSettings(PerformanceMode: 3) }).Errors,
            error => error.Path == "/applyMode");
    }

    [Theory]
    [InlineData(@"C:\Tools\GHelper.exe", null, true)]
    [InlineData(null, @"D:\GHelper\settings.json", true)]
    [InlineData(@"C:\Windows\System32\cmd.exe", null, false)]
    [InlineData(null, @"C:\Windows\win.ini", false)]
    public void The_paths_in_the_agent_settings_are_validated(string? exe, string? config, bool expected)
    {
        var settings = new AgentSettingsDocument(DocumentSchema.CurrentVersion, "PC") { GHelper = new GHelperPathSettings(exe, config) };

        Assert.Equal(expected, DocumentValidator.ValidateSettings(settings).IsValid);
    }

    [Fact]
    public async Task Apply_restarts_G_Helper_with_the_merged_configuration()
    {
        await SaveAsync(Turbo());
        int changes = 0;
        _ghelper.StateChanged += (_, _) => changes++;
        Assert.Equal(GHelperNames.CustomProfileValue, await ActiveAsync());

        GHelperApplyResult result = await _ghelper.ApplyProfileAsync("turbo", CancellationToken.None);

        Assert.True(result.Applied, result.Message);
        Assert.Equal((GHelperApplyModes.Restart, false), (result.Mode, result.FellBack));
        Assert.Equal((1, 1), (_platform.GHelper.RestartCount, changes));
        Assert.Equal("turbo", await ActiveAsync());
        Assert.Equal(1, _platform.GHelper.Config["performance_mode"].GetInt32());
        Assert.Equal("light", _platform.GHelper.Config["ui_mode"].GetString());

        // What the profile does not name stays.
        Assert.Equal(1, _platform.GHelper.Config["keyboard_brightness_ac"].GetInt32());
        GHelperStatus status = await _ghelper.GetStatusAsync(CancellationToken.None);
        Assert.True(status is { ShowInMenu: true, Running: true, ConfigReadable: true, ActiveProfileId: "turbo" });
    }

    [Fact]
    public async Task A_live_profile_changes_the_firmware_and_stays_active_until_somebody_else_changes_something()
    {
        await SaveAsync(Live());

        GHelperApplyResult result = await _ghelper.ApplyProfileAsync("quiet", CancellationToken.None);

        Assert.True(result.Applied, result.Message);
        Assert.Equal(GHelperApplyModes.Live, result.Mode);
        Assert.Equal((2, 80), _platform.GHelper.Firmware);
        Assert.Equal(0, _platform.GHelper.RestartCount);
        Assert.Equal(0, _platform.GHelper.Config["performance_mode"].GetInt32());
        Assert.Equal("quiet", await ActiveAsync());

        // The user switches the mode in G-Helper: the firmware follows G-Helper again.
        _platform.GHelper.ChangeConfig(GHelperConfigTests.Json("""{ "performance_mode": 1 }"""));
        Assert.Equal(GHelperNames.CustomProfileValue, await ActiveAsync());

        // Going back to the old mode does not bring the profile back.
        _platform.GHelper.ChangeConfig(GHelperConfigTests.Json("""{ "performance_mode": 0 }"""));
        Assert.Equal(GHelperNames.CustomProfileValue, await ActiveAsync());
    }

    [Fact]
    public async Task A_live_profile_falls_back_to_a_restart_only_when_it_may()
    {
        _platform.GHelper.SetLive(new GHelperLiveCapability(false, false, "No firmware interface."));
        await SaveAsync(Live());
        await SaveAsync(Live("strict") with { FallbackToRestart = false });

        GHelperApplyResult strict = await _ghelper.ApplyProfileAsync("strict", CancellationToken.None);
        Assert.False(strict.Applied);
        Assert.Contains("No firmware interface.", strict.Message, StringComparison.Ordinal);
        Assert.Equal(0, _platform.GHelper.RestartCount);

        GHelperApplyResult result = await _ghelper.ApplyProfileAsync("quiet", CancellationToken.None);
        Assert.True(result.Applied, result.Message);
        Assert.Equal((GHelperApplyModes.Restart, true), (result.Mode, result.FellBack));
        Assert.Contains("No firmware interface.", result.Message, StringComparison.Ordinal);
        Assert.Equal(2, _platform.GHelper.Config["performance_mode"].GetInt32());
        Assert.Equal("quiet", await ActiveAsync());
    }

    [Fact]
    public async Task The_profile_that_was_applied_last_wins_over_one_that_sets_more()
    {
        await SaveAsync(Turbo());
        await SaveAsync(new GHelperProfileDocument(DocumentSchema.CurrentVersion, "only_mode", "Only mode", new GHelperProfileSettings(PerformanceMode: 1)));

        await _ghelper.ApplyProfileAsync("turbo", CancellationToken.None);
        Assert.Equal("turbo", await ActiveAsync());

        await _ghelper.ApplyProfileAsync("only_mode", CancellationToken.None);
        Assert.Equal("only_mode", await ActiveAsync());
    }

    [Fact]
    public async Task Failures_carry_a_reason_and_a_code()
    {
        await SaveAsync(Turbo());
        await SaveAsync(Turbo("off") with { Enabled = false });

        Assert.Equal(ErrorCodes.InvalidVars, (await _ghelper.ApplyProfileAsync("missing", CancellationToken.None)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidVars, (await _ghelper.ApplyProfileAsync("off", CancellationToken.None)).ErrorCode);

        _platform.GHelper.FailNextApply("G-Helper did not start again.");
        GHelperApplyResult failed = await _ghelper.ApplyProfileAsync("turbo", CancellationToken.None);
        Assert.Equal((false, "G-Helper did not start again.", ErrorCodes.Internal), (failed.Applied, failed.Message, failed.ErrorCode));

        _platform.GHelper.SetAvailable(false);
        Assert.Equal(ErrorCodes.NoSession, (await _ghelper.ApplyProfileAsync("turbo", CancellationToken.None)).ErrorCode);
        Assert.Null(await _ghelper.GetActiveProfileValueAsync(CancellationToken.None));
        (GHelperConfigSnapshot? config, string? problem) = await _ghelper.ReadConfigAsync(CancellationToken.None);
        Assert.Null(config);
        Assert.NotNull(problem);
    }

    [Fact]
    public async Task The_menu_entry_depends_on_an_installation_or_a_path()
    {
        _platform.GHelper.SetInstalled(false);
        Assert.False((await _ghelper.GetStatusAsync(CancellationToken.None)).ShowInMenu);

        _platform.GHelper.SetInstalled(false, manualPath: true);
        Assert.True((await _ghelper.GetStatusAsync(CancellationToken.None)).ShowInMenu);

        using var linux = new GHelperProfileEngine(_config, UnsupportedGHelperProvider.Instance);
        GHelperStatus status = await linux.GetStatusAsync(CancellationToken.None);
        Assert.False(status.Supported);
        Assert.False(status.ShowInMenu);
        Assert.DoesNotContain(new GHelperBuiltinActions(_platform.Actions, linux, UnsupportedGHelperProvider.Instance).Actions, action => action.Name == GHelperNames.ActionName);
    }

    [Fact]
    public async Task Exposed_profiles_appear_in_the_manifest_as_a_select_bound_to_the_metric()
    {
        Assert.DoesNotContain(_manifest.Current.Commands, command => command.Id == GHelperNames.CommandId);

        await SaveAsync(Turbo());
        await SaveAsync(Live());
        await SaveAsync(Turbo("hidden") with { ExposeToHa = false });
        await SaveAsync(Turbo("off") with { Enabled = false });

        LinkManifest manifest = await WaitForManifestAsync(m =>
            m.Commands.Any(command => command.Id == GHelperNames.CommandId && command.Vars is [{ Options: ["quiet", "turbo"] }])
            && m.Metrics.Any(metric => metric.Id == GHelperNames.MetricId && metric.Options is ["quiet", "turbo", GHelperNames.CustomProfileValue]));

        CommandDescriptor command = Assert.Single(manifest.Commands, c => c.Id == GHelperNames.CommandId);
        Assert.Equal(["quiet", "turbo"], Assert.Single(command.Vars!).Options);
        Assert.Equal((HaControlTypes.Select, GHelperNames.Variable, GHelperNames.MetricId), (command.Control!.Type, command.Control.Var, command.Control.StateMetric));
        MetricDescriptor metric = Assert.Single(manifest.Metrics, m => m.Id == GHelperNames.MetricId);
        Assert.Equal(["quiet", "turbo", GHelperNames.CustomProfileValue], metric.Options);
    }

    [Fact]
    public async Task The_select_command_applies_the_profile_and_the_metric_follows()
    {
        await SaveAsync(Turbo());

        RunResult run = await _commands.RunAsync(new RunRequest(
            GHelperNames.CommandId,
            GHelperConfigTests.Json($$"""{ "{{GHelperNames.Variable}}": "turbo" }""")));

        Assert.True(run.Succeeded, run.StandardError);
        Assert.Equal(1, _platform.GHelper.RestartCount);
        IReadOnlyDictionary<string, object?> sampled = await _ghelperMetrics.SampleAsync([GHelperNames.MetricId], CancellationToken.None);
        Assert.Equal("turbo", sampled[GHelperNames.MetricId]);
    }

    [Fact]
    public async Task A_stored_command_cannot_shadow_the_generated_one()
    {
        await SaveAsync(Turbo());

        SaveResult<CommandDocument> saved = await _config.Local.SaveAsync(
            new CommandDocument(DocumentSchema.CommandVersion, GHelperNames.CommandId, "Shadow", true, true, RunAsValues.System, new BuiltinAction("sim.echo")),
            expectedRevision: 0,
            CancellationToken.None);

        Assert.Equal(ChangeStatus.Invalid, saved.Status);
        Assert.Contains(saved.Errors, error => error.Code == ValidationCodes.Conflict);
    }

    [Fact]
    public async Task After_a_restart_of_the_agent_the_metric_exists_at_once()
    {
        ConfigStoreOptions options = Options("restart");
        using (var previous = new ConfigStore(options, _clock))
        {
            await previous.LoadAsync(CancellationToken.None);
            Assert.True((await previous.Local.SaveAsync(Turbo(), expectedRevision: 0, CancellationToken.None)).IsApplied);
        }

        // The order of the DI container: the engines exist before the files are loaded, and loading raises no change events.
        using var config = new ConfigStore(options, _clock);
        using var ghelper = new GHelperProfileEngine(config, _platform.GHelper);
        using var provider = new GHelperProfileMetricProvider(ghelper);
        await using var metrics = new MetricEngine(config, [provider], _clock);
        Assert.DoesNotContain(metrics.Catalog, entry => entry.Id == GHelperNames.MetricId);

        await config.LoadAsync(CancellationToken.None);
        ghelper.Start();
        metrics.Start();

        Assert.Contains(metrics.Catalog, entry => entry.Id == GHelperNames.MetricId);
    }

    private ConfigStoreOptions Options(string name)
    {
        return new ConfigStoreOptions
        {
            ConfigDirectory = Path.Combine(_directory, name, "config"),
            ScriptsDirectory = Path.Combine(_directory, name, "scripts"),
        };
    }

    private static GHelperProfileDocument Turbo(string id = "turbo")
    {
        return new GHelperProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            "Turbo",
            new GHelperProfileSettings(PerformanceMode: 1, GpuMode: GHelperGpuModes.Standard, ChargeLimitPercent: 100),
            GHelperConfigTests.Json("""{ "ui_mode": "light" }"""));
    }

    private static GHelperProfileDocument Live(string id = "quiet")
    {
        return new GHelperProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            "Quiet",
            new GHelperProfileSettings(PerformanceMode: 2, ChargeLimitPercent: 80),
            ApplyMode: GHelperApplyModes.Live);
    }

    private Task<string?> ActiveAsync() => _ghelper.GetActiveProfileValueAsync(CancellationToken.None);

    private sealed class InMemoryRunHistory : IRunHistory
    {
        public Task AddAsync(RunRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<RunRecord?> GetAsync(string runId, CancellationToken cancellationToken = default) => Task.FromResult<RunRecord?>(null);

        public Task<IReadOnlyList<RunRecord>> QueryAsync(RunQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RunRecord>>([]);

        public Task<int> PruneAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private async Task SaveAsync(GHelperProfileDocument profile)
    {
        SaveResult<GHelperProfileDocument> saved = await _config.Local.SaveAsync(profile, expectedRevision: 0, CancellationToken.None);
        Assert.True(saved.IsApplied, string.Join("; ", saved.Errors.Select(error => error.Path + ": " + error.Message)));
    }

    private async Task<LinkManifest> WaitForManifestAsync(Func<LinkManifest, bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !predicate(_manifest.Current))
        {
            await Task.Delay(15);
        }

        return _manifest.Current;
    }
}
