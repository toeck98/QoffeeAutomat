using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Displays;
using QoffeeAutomat.Core.Events;
using QoffeeAutomat.Core.Execution;
using QoffeeAutomat.Core.History;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Core.Metrics;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Core.Validation;
using QoffeeAutomat.Platform.Simulated;
using LinkManifest = QoffeeAutomat.Contracts.Link.Manifest;

namespace QoffeeAutomat.Core.Tests.Displays;

/// <summary>Core tests for display profiles (<see cref="DisplayProfileEngine"/>, <see cref="DisplayProfileCommands"/>, <see cref="DisplayBuiltinActions"/>, D-054, T727).</summary>
[Trait("Category", "Displays")]
public sealed class DisplayProfileTests : IDisposable
{
    private readonly string _directory;
    private readonly SimulatedClock _clock = new();
    private readonly SimulatedPlatform _platform;
    private readonly ConfigStore _config;
    private readonly DisplayProfileEngine _displays;
    private readonly DisplayProfileMetricProvider _displayMetrics;
    private readonly DisplayBuiltinActions _actions;
    private readonly CommandRegistry _registry;
    private readonly CommandEngine _commands;
    private readonly MetricEngine _metrics;
    private readonly ManifestService _manifest;

    public DisplayProfileTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "qa-displays-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);

        _platform = new SimulatedPlatform(_clock);
        _config = new ConfigStore(
            new ConfigStoreOptions
            {
                ConfigDirectory = Path.Combine(_directory, "config"),
                ScriptsDirectory = Path.Combine(_directory, "scripts"),
            },
            _clock);
        _displays = new DisplayProfileEngine(_config, _platform.Displays, _clock);
        _displayMetrics = new DisplayProfileMetricProvider(_displays);
        _actions = new DisplayBuiltinActions(_platform.Actions, _displays, _platform.Displays);
        _registry = new CommandRegistry(_config);

        var launcher = new RoutingProcessLauncher(new ProcessRunner(_clock), _platform.Session, _platform.ElevatedLauncher);
        _commands = new CommandEngine(
            _registry,
            [new ProcessActionHandler(), new BuiltinActionHandler(_actions, _platform.Session)],
            launcher,
            new InMemoryRunHistory(),
            new EventBus(_clock),
            _clock,
            session: _platform.Session);
        _metrics = new MetricEngine(_config, [_platform.Metrics, _displayMetrics], _clock, session: _platform.Session);
        _manifest = new ManifestService(
            _registry,
            _metrics,
            () => new AgentInfo("sim-id", "SimPC", "1.0.0", "simulated", "x64", "SIM-PC", []),
            config: _config);
        _displays.Start();
        _metrics.Start();
    }

    public void Dispose()
    {
        _commands.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _metrics.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _manifest.Dispose();
        _registry.Dispose();
        _displayMetrics.Dispose();
        _displays.Dispose();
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
    public void Validator_accepts_a_valid_profile_and_rejects_broken_ones()
    {
        Assert.True(DocumentValidator.ValidateDisplayProfile(DeskProfile()).IsValid);

        DisplayMonitorConfig good = DeskProfile().Monitors[0];
        ValidationResult bad = DocumentValidator.ValidateDisplayProfile(new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            "Bad-Id",
            string.Empty,
            [good with { Rotation = 45, Width = 0, DpiScalePercent = 20 }, good with { Primary = true }]));
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Errors, e => e.Path == "/id");
        Assert.Contains(bad.Errors, e => e.Path == "/name");
        Assert.Contains(bad.Errors, e => e.Path == "/monitors/0/rotation");
        Assert.Contains(bad.Errors, e => e.Path == "/monitors/0/width");
        Assert.Contains(bad.Errors, e => e.Path == "/monitors/0/dpiScalePercent");
        Assert.Contains(bad.Errors, e => e.Path == "/monitors/1/devicePath" && e.Code == ValidationCodes.Duplicate);

        ValidationResult none = DocumentValidator.ValidateDisplayProfile(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "empty", "Empty", []));
        Assert.Contains(none.Errors, e => e.Path == "/monitors" && e.Code == ValidationCodes.Required);

        ValidationResult allOff = DocumentValidator.ValidateDisplayProfile(
            new DisplayProfileDocument(DocumentSchema.CurrentVersion, "dark", "Dark", [good with { Enabled = false, Primary = false }]));
        Assert.Contains(allOff.Errors, e => e.Path == "/monitors");

        ValidationResult noPrimary = DocumentValidator.ValidateDisplayProfile(
            new DisplayProfileDocument(DocumentSchema.CurrentVersion, "nop", "No primary", [good with { Primary = false }]));
        Assert.Contains(noPrimary.Errors, e => e.Path == "/monitors");
    }

    [Fact]
    public async Task Active_profile_follows_the_live_topology()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());
        await SaveAsync(DeskProfile("disabled_copy", enabled: false));

        Assert.Equal("desk", await _displays.GetActiveProfileValueAsync(CancellationToken.None));

        DisplayTopologySnapshot snapshot = await _displays.GetCurrentAsync(CancellationToken.None);
        Assert.True(snapshot.Supported);
        Assert.Equal("desk", snapshot.ActiveProfileId);
        Assert.Equal(3, snapshot.Monitors.Count);
        Assert.False(snapshot.PendingConfirmation);
        Assert.Null(snapshot.RevertInSeconds);

        // A moved monitor matches no profile any more.
        List<DisplayMonitorLive> moved = SimulatedDisplayConfigProvider.DefaultDesktop();
        moved[1] = moved[1] with { Y = 200 };
        _platform.Displays.SetDesktop(moved);
        Assert.Equal(DisplayNames.CustomProfileValue, await _displays.GetActiveProfileValueAsync(CancellationToken.None));

        // An extra enabled monitor is a different topology too.
        List<DisplayMonitorLive> extra = SimulatedDisplayConfigProvider.DefaultDesktop();
        extra[2] = extra[2] with { Enabled = true, X = 4480 };
        _platform.Displays.SetDesktop(extra);
        Assert.Equal(DisplayNames.CustomProfileValue, await _displays.GetActiveProfileValueAsync(CancellationToken.None));
    }

    [Fact]
    public void Matching_uses_edid_ids_when_the_device_path_changed()
    {
        DisplayProfileDocument desk = DeskProfile();
        DisplayProfileDocument renamed = desk with
        {
            Monitors = [.. desk.Monitors.Select(monitor => monitor with { DevicePath = monitor.DevicePath + "#changed" })],
        };

        string? active = DisplayProfileEngine.FindActiveProfile(
            [.. SimulatedDisplayConfigProvider.DefaultDesktop()],
            [renamed]);
        Assert.Equal("desk", active);
    }

    [Theory]
    [InlineData(1920, 1080, 0, 1920, 1080)]
    [InlineData(1080, 1920, 0, 1080, 1920)]
    [InlineData(1920, 1080, 90, 1080, 1920)]
    [InlineData(1920, 1080, 270, 1080, 1920)]
    [InlineData(1080, 1920, 90, 1080, 1920)]
    [InlineData(1080, 1920, 270, 1080, 1920)]
    [InlineData(1920, 1080, 180, 1920, 1080)]
    [InlineData(1080, 1920, 180, 1080, 1920)]
    [InlineData(1080, 1080, 90, 1080, 1080)]
    [InlineData(1080, 1080, 270, 1080, 1080)]
    [InlineData(2560, 1440, 270, 1440, 2560)]
    public void Footprint_is_upright_only_for_a_wider_than_tall_size_turned_by_90_or_270_degrees(int width, int height, int rotation, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((expectedWidth, expectedHeight), DisplayGeometry.Footprint(width, height, rotation));
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080, 0, true)]
    [InlineData(1920, 1080, 1080, 1920, 0, false)]
    [InlineData(1920, 1080, 1080, 1920, 180, false)]
    [InlineData(1080, 1920, 1920, 1080, 180, false)]
    [InlineData(1920, 1080, 1920, 1080, 180, true)]
    [InlineData(1080, 1920, 1920, 1080, 90, true)]
    [InlineData(1920, 1080, 1080, 1920, 90, true)]
    [InlineData(1080, 1920, 1920, 1080, 270, true)]
    [InlineData(1920, 1080, 1080, 1920, 270, true)]
    [InlineData(1920, 1080, 1920, 1080, 270, true)]
    [InlineData(1080, 1920, 1080, 1920, 270, true)]
    [InlineData(1080, 1080, 1080, 1080, 90, true)]
    [InlineData(1920, 1200, 1920, 1080, 270, false)]
    [InlineData(1200, 1920, 1920, 1080, 270, false)]
    public void Dimensions_match_in_both_orientations_only_for_90_and_270_degrees(int actualWidth, int actualHeight, int wantedWidth, int wantedHeight, int rotation, bool expected)
    {
        Assert.Equal(expected, DisplayGeometry.DimensionsMatch(actualWidth, actualHeight, wantedWidth, wantedHeight, rotation));
    }

    [Theory]
    [InlineData(1080, 1920, 270, true)]
    [InlineData(1920, 1080, 270, true)]
    [InlineData(1080, 1920, 90, true)]
    [InlineData(1920, 1080, 90, true)]
    [InlineData(1080, 1920, 0, false)]
    [InlineData(1080, 1920, 180, false)]
    public void A_profile_of_a_rotated_monitor_matches_the_live_topology_in_either_orientation(int liveWidth, int liveHeight, int rotation, bool expected)
    {
        // The profile of a real PC: the DELL AW2518HF is saved as 1920×1080 at the rotation under test.
        DisplayProfileDocument profile = RotatedProfile(1920, 1080, rotation);

        Assert.Equal(expected ? "rotated" : null, DisplayProfileEngine.FindActiveProfile(RotatedLive(liveWidth, liveHeight, rotation), [profile]));
    }

    [Theory]
    [InlineData(1920, 1080, 270, true)]
    [InlineData(1080, 1920, 270, true)]
    [InlineData(1920, 1080, 0, true)]
    [InlineData(1080, 1920, 0, false)]
    [InlineData(1920, 1080, 180, true)]
    [InlineData(1080, 1920, 180, false)]
    public void A_profile_saved_in_the_desktop_orientation_matches_the_live_topology_in_either_orientation(int liveWidth, int liveHeight, int rotation, bool expected)
    {
        // Saved as 1080×1920 for the turned cases; for 0° and 180° the saved size is 1920×1080 and a swapped live size must not match.
        int savedWidth = rotation is 90 or 270 ? 1080 : 1920;
        int savedHeight = rotation is 90 or 270 ? 1920 : 1080;
        DisplayProfileDocument profile = RotatedProfile(savedWidth, savedHeight, rotation);

        Assert.Equal(expected ? "rotated" : null, DisplayProfileEngine.FindActiveProfile(RotatedLive(liveWidth, liveHeight, rotation), [profile]));
    }

    [Fact]
    public void The_rotation_of_a_profile_is_still_compared_exactly()
    {
        DisplayProfileDocument profile = RotatedProfile(1920, 1080, 270);

        Assert.Null(DisplayProfileEngine.FindActiveProfile(RotatedLive(1080, 1920, 90), [profile]));
        Assert.Null(DisplayProfileEngine.FindActiveProfile(RotatedLive(1920, 1080, 0), [profile]));
    }

    [Fact]
    public async Task Apply_switches_the_topology_and_raises_state_changed()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());
        int changes = 0;
        _displays.StateChanged += (_, _) => changes++;

        DisplayApplyResult result = await _displays.ApplyProfileAsync("tv", confirmSeconds: null, CancellationToken.None);
        Assert.True(result.Applied, result.Message);
        Assert.False(result.PendingConfirmation);
        Assert.Null(result.RevertInSeconds);
        Assert.Equal(1, _platform.Displays.ApplyCount);
        Assert.Equal(1, changes);
        Assert.Equal("tv", await _displays.GetActiveProfileValueAsync(CancellationToken.None));

        DisplayMonitorLive tv = (await _platform.Displays.QueryAsync(CancellationToken.None)).Monitors.Single(monitor => monitor.DevicePath == SimulatedDisplayConfigProvider.TvPath);
        Assert.True(tv.Enabled);
        Assert.True(tv.Primary);
        Assert.Equal(3840, tv.Width);
        Assert.Equal(150, tv.DpiScalePercent);
        Assert.True(tv.HdrEnabled);
    }

    [Fact]
    public async Task Apply_with_confirmation_waits_and_confirm_keeps_the_change()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());

        DisplayApplyResult result = await _displays.ApplyProfileAsync("tv", DisplayNames.DefaultConfirmSeconds, CancellationToken.None);
        Assert.True(result.Applied, result.Message);
        Assert.True(result.PendingConfirmation);
        Assert.Equal(DisplayNames.DefaultConfirmSeconds, result.RevertInSeconds);
        Assert.True(_displays.PendingConfirmation);

        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(DisplayNames.DefaultConfirmSeconds - 6, _displays.RevertInSeconds);
        DisplayTopologySnapshot pending = await _displays.GetCurrentAsync(CancellationToken.None);
        Assert.True(pending.PendingConfirmation);
        Assert.Equal(9, pending.RevertInSeconds);

        DisplayApplyResult confirmed = await _displays.ConfirmPendingAsync(CancellationToken.None);
        Assert.True(confirmed.Applied);
        Assert.False(_displays.PendingConfirmation);

        // Nothing is reverted any more.
        _clock.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(50);
        Assert.Equal(1, _platform.Displays.ApplyCount);
        Assert.Equal("tv", await _displays.GetActiveProfileValueAsync(CancellationToken.None));

        DisplayApplyResult again = await _displays.ConfirmPendingAsync(CancellationToken.None);
        Assert.False(again.Applied);
    }

    [Fact]
    public async Task Unconfirmed_change_is_reverted_when_the_time_runs_out()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());
        int changes = 0;

        await _displays.ApplyProfileAsync("tv", DisplayNames.DefaultConfirmSeconds, CancellationToken.None);
        Assert.Equal("tv", await _displays.GetActiveProfileValueAsync(CancellationToken.None));
        _displays.StateChanged += (_, _) => Interlocked.Increment(ref changes);

        _clock.Advance(TimeSpan.FromSeconds(DisplayNames.DefaultConfirmSeconds + 1));
        await WaitUntilAsync(async () => await _displays.GetActiveProfileValueAsync(CancellationToken.None) == "desk");

        Assert.False(_displays.PendingConfirmation);
        Assert.Equal(2, _platform.Displays.ApplyCount);
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref changes) >= 1));
    }

    [Fact]
    public async Task Revert_restores_the_previous_topology_at_once()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());

        DisplayApplyResult nothing = await _displays.RevertPendingAsync(CancellationToken.None);
        Assert.False(nothing.Applied);

        await _displays.ApplyProfileAsync("tv", 30, CancellationToken.None);
        DisplayApplyResult reverted = await _displays.RevertPendingAsync(CancellationToken.None);
        Assert.True(reverted.Applied, reverted.Message);
        Assert.False(reverted.PendingConfirmation);
        Assert.False(_displays.PendingConfirmation);
        Assert.Equal("desk", await _displays.GetActiveProfileValueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_second_change_while_pending_still_reverts_to_the_original_topology()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());
        await SaveAsync(DeskProfile("desk_flipped", flipped: true));

        await _displays.ApplyProfileAsync("tv", 30, CancellationToken.None);
        await _displays.ApplyProfileAsync("desk_flipped", 30, CancellationToken.None);
        Assert.True(_displays.PendingConfirmation);

        DisplayApplyResult reverted = await _displays.RevertPendingAsync(CancellationToken.None);
        Assert.True(reverted.Applied, reverted.Message);
        Assert.Equal("desk", await _displays.GetActiveProfileValueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Failed_apply_reports_the_error_and_starts_no_timer()
    {
        await SaveAsync(TvProfile());
        _platform.Displays.FailNextApply("The driver said no.");

        DisplayApplyResult failed = await _displays.ApplyProfileAsync("tv", 15, CancellationToken.None);
        Assert.False(failed.Applied);
        Assert.Equal("The driver said no.", failed.Message);
        Assert.False(failed.PendingConfirmation);
        Assert.False(_displays.PendingConfirmation);

        DisplayApplyResult unknown = await _displays.ApplyProfileAsync("missing", null, CancellationToken.None);
        Assert.False(unknown.Applied);
        Assert.Equal(ErrorCodes.InvalidVars, unknown.ErrorCode);

        await SaveAsync(DeskProfile(enabled: false));
        DisplayApplyResult disabled = await _displays.ApplyProfileAsync("desk", null, CancellationToken.None);
        Assert.False(disabled.Applied);

        _platform.Displays.SetSupported(false);
        await SaveAsync(DeskProfile("other"));
        DisplayApplyResult unsupported = await _displays.ApplyProfileAsync("other", 15, CancellationToken.None);
        Assert.False(unsupported.Applied);
        Assert.Equal(ErrorCodes.BadRequest, unsupported.ErrorCode);
    }

    [Fact]
    public async Task Built_in_action_applies_a_profile_and_exists_only_where_displays_are_supported()
    {
        await SaveAsync(TvProfile());

        BuiltinActionDescriptor descriptor = Assert.Single(_actions.Actions, action => action.Name == DisplayNames.ActionName);
        Assert.Equal(RunAsValues.System, descriptor.RunAs);
        ParameterDefinition parameter = Assert.Single(descriptor.Parameters);
        Assert.Equal(DisplayNames.Variable, parameter.Name);
        Assert.True(parameter.Required);

        ExecutionResult ok = await _actions.ExecuteAsync(
            DisplayNames.ActionName,
            new Dictionary<string, object> { [DisplayNames.Variable] = "tv" },
            CancellationToken.None);
        Assert.True(ok.Succeeded, ok.StandardError);
        Assert.Equal("tv", await _displays.GetActiveProfileValueAsync(CancellationToken.None));

        ExecutionResult unknown = await _actions.ExecuteAsync(
            DisplayNames.ActionName,
            new Dictionary<string, object> { [DisplayNames.Variable] = "nope" },
            CancellationToken.None);
        Assert.False(unknown.Succeeded);
        Assert.Equal(ErrorCodes.InvalidVars, unknown.ErrorCode);

        var unsupported = new DisplayBuiltinActions(_platform.Actions, _displays, UnsupportedDisplayConfigProvider.Instance);
        Assert.DoesNotContain(unsupported.Actions, action => action.Name == DisplayNames.ActionName);
        ExecutionResult refused = await unsupported.ExecuteAsync(
            DisplayNames.ActionName,
            new Dictionary<string, object> { [DisplayNames.Variable] = "tv" },
            CancellationToken.None);
        Assert.False(refused.Succeeded);
    }

    [Fact]
    public async Task Exposed_profiles_appear_in_the_manifest_as_a_select_bound_to_the_profile_metric()
    {
        LinkManifest empty = _manifest.Current;
        Assert.DoesNotContain(empty.Commands, command => command.Id == DisplayNames.CommandId);
        Assert.DoesNotContain(empty.Metrics, metric => metric.Id == DisplayNames.MetricId);

        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());
        await SaveAsync(DeskProfile("hidden", exposeToHa: false));
        await SaveAsync(DeskProfile("off", enabled: false));

        LinkManifest manifest = await WaitForManifestAsync(m =>
            m.Commands.Any(command => command.Id == DisplayNames.CommandId
                && command.Vars is [var v] && v.Options is not null && v.Options.Contains("tv", StringComparer.Ordinal))
            && m.Metrics.Any(metric => metric.Id == DisplayNames.MetricId
                && metric.Options is not null && metric.Options.Contains("tv", StringComparer.Ordinal)));

        CommandDescriptor command = Assert.Single(manifest.Commands, c => c.Id == DisplayNames.CommandId);
        Assert.NotNull(command.Control);
        Assert.Equal(HaControlTypes.Select, command.Control.Type);
        Assert.Equal(DisplayNames.Variable, command.Control.Var);
        Assert.Equal(DisplayNames.MetricId, command.Control.StateMetric);
        VariableDescriptor variable = Assert.Single(command.Vars!);
        Assert.Equal(DisplayNames.Variable, variable.Name);
        Assert.Equal(ParameterTypes.Choice, variable.Type);
        Assert.True(variable.Required);
        Assert.Equal(["desk", "tv"], variable.Options);

        MetricDescriptor metric = Assert.Single(manifest.Metrics, m => m.Id == DisplayNames.MetricId);
        Assert.Equal("enum", metric.ValueType);
        Assert.Equal(["desk", "tv", DisplayNames.CustomProfileValue], metric.Options);
    }

    [Fact]
    public async Task Select_command_switches_the_profile_and_the_metric_follows()
    {
        await SaveAsync(DeskProfile());
        await SaveAsync(TvProfile());

        RunResult run = await _commands.RunAsync(new RunRequest(DisplayNames.CommandId, StringVar("tv")));
        Assert.True(run.Succeeded, run.StandardError);
        Assert.Equal(1, _platform.Displays.ApplyCount);

        IReadOnlyDictionary<string, object?> sampled = await _displayMetrics.SampleAsync([DisplayNames.MetricId], CancellationToken.None);
        Assert.Equal("tv", sampled[DisplayNames.MetricId]);

        RunResult invalid = await _commands.RunAsync(new RunRequest(DisplayNames.CommandId, StringVar("missing")));
        Assert.False(invalid.Succeeded);
    }

    [Fact]
    public async Task Stored_command_cannot_shadow_the_display_command()
    {
        await SaveAsync(DeskProfile());

        var shadow = new CommandDocument(
            DocumentSchema.CommandVersion,
            DisplayNames.CommandId,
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
    public async Task After_a_restart_the_display_profile_metric_of_profiles_loaded_from_disk_is_in_the_catalog_and_live_at_once()
    {
        var options = new ConfigStoreOptions
        {
            ConfigDirectory = Path.Combine(_directory, "restart", "config"),
            ScriptsDirectory = Path.Combine(_directory, "restart", "scripts"),
        };

        // The previous run of the agent saved config/displays/desk.json.
        using (var previous = new ConfigStore(options, _clock))
        {
            await previous.LoadAsync(CancellationToken.None);
            Assert.True((await previous.Local.SaveAsync(DeskProfile(), expectedRevision: 0, CancellationToken.None)).IsApplied);
        }

        // The order of the DI container: the engines exist before ConfigLoadService loads the files, and loading raises no change events.
        using var config = new ConfigStore(options, _clock);
        using var displays = new DisplayProfileEngine(config, _platform.Displays, _clock);
        using var displayMetrics = new DisplayProfileMetricProvider(displays);
        await using var metrics = new MetricEngine(config, [displayMetrics], _clock);
        Assert.DoesNotContain(metrics.Catalog, entry => entry.Id == DisplayNames.MetricId);

        // ConfigLoadService, then EngineStartService.
        await config.LoadAsync(CancellationToken.None);
        displays.Start();
        metrics.Start();

        Assert.Contains(metrics.Catalog, entry => entry.Id == DisplayNames.MetricId);
        using MetricSubscription subscription = metrics.Subscribe(MetricSelection.From([DisplayNames.MetricId]));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        object? value = null;
        while (!Equals(value, "desk"))
        {
            MetricUpdate update = await subscription.Updates.ReadAsync(timeout.Token);
            if (update.Values.TryGetValue(DisplayNames.MetricId, out object? current))
            {
                value = current;
            }
        }
    }

    private async Task SaveAsync(DisplayProfileDocument profile)
    {
        SaveResult<DisplayProfileDocument> saved = await _config.Local.SaveAsync(profile, expectedRevision: 0, CancellationToken.None);
        Assert.True(saved.IsApplied, string.Join("; ", saved.Errors.Select(e => e.Path + ": " + e.Message)));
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

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(15);
        }

        Assert.True(await condition(), "The condition was not met in time.");
    }

    /// <summary>The default simulated desktop as a profile: primary and secondary on, the TV off.</summary>
    private static DisplayProfileDocument DeskProfile(string id = "desk", bool enabled = true, bool exposeToHa = true, bool flipped = false)
    {
        List<DisplayMonitorLive> desktop = SimulatedDisplayConfigProvider.DefaultDesktop();
        DisplayMonitorConfig primary = desktop[0].ToConfig();
        DisplayMonitorConfig secondary = desktop[1].ToConfig();
        DisplayMonitorConfig tv = desktop[2].ToConfig();
        if (flipped)
        {
            // Secondary left of the primary; the primary moves right by the width of the secondary.
            primary = primary with { X = 1920 };
            secondary = secondary with { X = 0 };
            primary = primary with { Primary = false };
            secondary = secondary with { Primary = true };
        }

        return new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            char.ToUpperInvariant(id[0]) + id[1..],
            [primary, secondary, tv],
            Enabled: enabled,
            ExposeToHa: exposeToHa);
    }

    private const string RotatedTvPath = @"\\?\DISPLAY#TCL9653#5&210cbdce&0&UID8453#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string RotatedDellPath = @"\\?\DISPLAY#DELA101#5&210cbdce&0&UID8449#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>A 4K TV and a DELL monitor next to it that is turned by <paramref name="rotation"/>; the DELL is saved with the given size.</summary>
    private static DisplayProfileDocument RotatedProfile(int dellWidth, int dellHeight, int rotation)
    {
        return new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            "rotated",
            "Rotated",
            [
                new DisplayMonitorConfig(RotatedTvPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120),
                new DisplayMonitorConfig(RotatedDellPath, "DELL AW2518HF", 8449, 44048, 41217, true, false, 3840, 116, dellWidth, dellHeight, 119.982, rotation),
            ]);
    }

    /// <summary>The live topology that belongs to <see cref="RotatedProfile"/>, with the DELL reported in the given size.</summary>
    private static IReadOnlyList<DisplayMonitorLive> RotatedLive(int dellWidth, int dellHeight, int rotation)
    {
        return
        [
            new DisplayMonitorLive(RotatedTvPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120),
            new DisplayMonitorLive(RotatedDellPath, "DELL AW2518HF", 8449, 44048, 41217, true, false, 3840, 116, dellWidth, dellHeight, 119.982, rotation),
        ];
    }

    /// <summary>Only the 4K TV, primary at 150 % with HDR; everything else off.</summary>
    private static DisplayProfileDocument TvProfile()
    {
        List<DisplayMonitorLive> desktop = SimulatedDisplayConfigProvider.DefaultDesktop();
        return new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            "tv",
            "TV",
            [
                desktop[0].ToConfig() with { Enabled = false, Primary = false },
                desktop[1].ToConfig() with { Enabled = false, Primary = false },
                desktop[2].ToConfig() with { Enabled = true, Primary = true, X = 0, Y = 0, DpiScalePercent = 150, HdrEnabled = true },
            ]);
    }

    private static Dictionary<string, JsonElement> StringVar(string value)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [DisplayNames.Variable] = doc.RootElement.Clone(),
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
