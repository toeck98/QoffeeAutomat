using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.SessionHost.Actions;

namespace QoffeeAutomat.Platform.Windows.Tests.Actions;

/// <summary>
/// The planning of <c>SetDisplayConfig</c> (PLAN.md S11, D-054, T727) with the real three-monitor setup that failed with "Falscher
/// Parameter" (ERROR_INVALID_PARAMETER): a TCL TV as primary at 3840×2160@120, a DELL AW2518HF turned by 270° that Windows reports as
/// 1920×1080 at 3840,116 with 119.982 Hz, and a SAMSUNG TV that is off and that the profile "tvmode" switches on with 120 Hz. The
/// profiles are the saved documents of that PC, unchanged.
/// </summary>
[Trait("Category", "Displays")]
public sealed class DisplayConfigPlannerTests
{
    private const long Gpu = 0x0000_0001_0000_5A3CL;
    private const string TclPath = @"\\?\DISPLAY#TCL9653#5&210cbdce&0&UID8453#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string DellPath = @"\\?\DISPLAY#DELA101#5&210cbdce&0&UID8449#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string SamsungPath = @"\\?\DISPLAY#SAM721B#5&210cbdce&0&UID8448#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    private static readonly DisplayTargetKey Samsung = new(Gpu, 8448);
    private static readonly DisplayTargetKey Dell = new(Gpu, 8449);
    private static readonly DisplayTargetKey Tcl = new(Gpu, 8453);

    // The rationals as the driver lists them: 119.982 Hz is not 119982/1000, which is why a rate saved with three decimals is only close.
    private static readonly DisplayRefreshRate TclRate = new(120_000, 1_000);
    private static readonly DisplayRefreshRate DellRate = new(239_964, 2_000);
    private static readonly DisplayRefreshRate SamsungRate = new(120, 1);

    private static readonly DisplayLiveTarget[] Targets =
    [
        new(Tcl, TclPath, "Beyond TV", 27728, 38483, HdrSupported: true, HdrEnabled: true),
        new(Dell, DellPath, "DELL AW2518HF", 44048, 41217, HdrSupported: true),
        new(Samsung, SamsungPath, "SAMSUNG", 11596, 29211),
    ];

    /// <summary>The profile <c>deskmode_2screens</c> of that PC.</summary>
    private static readonly DisplayMonitorConfig[] DeskMode =
    [
        new(TclPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120, 0, 125, true),
        new(DellPath, "DELL AW2518HF", 8449, 44048, 41217, true, false, 3840, 116, 1920, 1080, 119.982, 270, 125, false),
        new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, false, false, 5760, 0, 3840, 2160, 60, 0),
    ];

    /// <summary>The profile <c>tvmode</c> of that PC.</summary>
    private static readonly DisplayMonitorConfig[] TvMode =
    [
        new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, true, true, 0, 0, 3840, 2160, 120, 0, 200, true),
        new(DellPath, "DELL AW2518HF", 8449, 44048, 41217, false, false, 3840, 116, 1920, 1080, 60, 0),
        new(TclPath, "Beyond TV", 8453, 27728, 38483, false, false, 5760, 0, 3840, 2160, 60, 0),
    ];

    [Fact]
    public void Re_applying_the_desk_profile_keeps_both_target_modes_including_the_one_of_the_rotated_monitor()
    {
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(DeskTopology(), Targets, DeskMode);

        Assert.Null(plan.Problem);
        DisplayConfigAttempt first = plan.Attempts[0];
        Assert.Equal("exact refresh rates", first.Name);

        DisplayPlannedPath tcl = PathOf(first, Tcl);
        DisplayPlannedPath dell = PathOf(first, Dell);

        // Both keep their current source and their current target mode, so nothing is rounded or guessed.
        Assert.Equal(0u, first.Sources[tcl.SourceIndex].Source.SourceId);
        Assert.Equal(1u, first.Sources[dell.SourceIndex].Source.SourceId);
        Assert.NotNull(tcl.TargetModeOfPath);
        Assert.NotNull(dell.TargetModeOfPath);
        Assert.Equal(DellRate, dell.Refresh);
        Assert.Equal(270, dell.Rotation);

        // The source of the rotated monitor is handed back exactly as Windows reported it.
        DisplayPlannedSource dellSource = first.Sources[dell.SourceIndex];
        Assert.Equal((1920, 1080, 3840, 116), (dellSource.Width, dellSource.Height, dellSource.X, dellSource.Y));
        DisplayPlannedSource tclSource = first.Sources[tcl.SourceIndex];
        Assert.Equal((3840, 2160, 0, 0), (tclSource.Width, tclSource.Height, tclSource.X, tclSource.Y));
    }

    [Fact]
    public void The_tv_profile_switches_the_samsung_on_with_a_progressive_120_hz_path_on_a_free_source()
    {
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(DeskTopology(), Targets, TvMode);

        Assert.Null(plan.Problem);
        DisplayResolvedMonitor resolved = Assert.Single(plan.Monitors);
        Assert.Equal(Samsung, resolved.Target.Key);

        DisplayConfigAttempt first = plan.Attempts[0];
        DisplayPlannedPath samsung = Assert.Single(first.Paths);

        // A rate without a scan line ordering is what SetDisplayConfig answered with ERROR_INVALID_PARAMETER.
        Assert.Equal(new DisplayRefreshRate(120, 1), samsung.Refresh);
        Assert.Equal(DisplayConfigPlanner.ScanLineProgressive, samsung.ScanLineOrdering);
        Assert.Equal(DisplayConfigPlanner.ScalingPreferred, samsung.Scaling);
        Assert.Null(samsung.TargetModeOfPath);

        // It takes a source that nothing shows now (not 0 of the TCL, not 1 of the DELL) and becomes the primary monitor at 0,0.
        DisplayPlannedSource source = first.Sources[samsung.SourceIndex];
        Assert.Equal(2u, source.Source.SourceId);
        Assert.Equal((3840, 2160, 0, 0), (source.Width, source.Height, source.X, source.Y));
    }

    [Fact]
    public void The_tv_profile_falls_back_to_a_rate_that_windows_chooses_when_the_samsung_cannot_do_120_hz()
    {
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(DeskTopology(), Targets, TvMode);

        DisplayConfigAttempt chosen = Assert.Single(plan.Attempts, attempt => attempt.Name == "refresh rates chosen by Windows");
        DisplayPlannedPath samsung = Assert.Single(chosen.Paths);
        Assert.False(samsung.Refresh.IsSpecified);
        Assert.Equal(DisplayConfigPlanner.ScanLineUnspecified, samsung.ScanLineOrdering);
    }

    [Fact]
    public void Switching_back_to_the_desk_profile_tries_the_saved_rate_then_broadcast_rates_then_windows_and_then_the_swapped_portrait_size()
    {
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(TvTopology(), Targets, DeskMode);

        Assert.Null(plan.Problem);
        Assert.Equal(
            [
                "exact refresh rates",
                "broadcast refresh rates",
                "refresh rates chosen by Windows",
                "exact refresh rates with the size of rotated monitors swapped",
                "broadcast refresh rates with the size of rotated monitors swapped",
                "refresh rates chosen by Windows with the size of rotated monitors swapped",
            ],
            plan.Attempts.Select(attempt => attempt.Name).ToArray());

        // 119.982 Hz first exactly (59991/500), then as the 120 Hz that the driver lists; whole rates add nothing new here.
        Assert.Equal(new DisplayRefreshRate(59_991, 500), PathOf(plan.Attempts[0], Dell).Refresh);
        Assert.Equal(new DisplayRefreshRate(120, 1), PathOf(plan.Attempts[1], Dell).Refresh);
        Assert.False(PathOf(plan.Attempts[2], Dell).Refresh.IsSpecified);

        // The last variants hand the rotated DELL over upright, in case Windows wants the size of the desktop instead of the panel.
        DisplayConfigAttempt swapped = plan.Attempts[3];
        DisplayPlannedSource dell = swapped.Sources[PathOf(swapped, Dell).SourceIndex];
        Assert.Equal((1080, 1920, 3840, 116), (dell.Width, dell.Height, dell.X, dell.Y));
        DisplayPlannedSource tcl = swapped.Sources[PathOf(swapped, Tcl).SourceIndex];
        Assert.Equal((3840, 2160), (tcl.Width, tcl.Height));
    }

    [Fact]
    public void Every_variant_pairs_a_rate_with_a_scan_line_ordering_and_no_rate_with_none()
    {
        foreach ((List<DisplayPathSnapshot> topology, DisplayMonitorConfig[] profile) in new[]
        {
            (DeskTopology(), DeskMode),
            (DeskTopology(), TvMode),
            (TvTopology(), DeskMode),
            (TvTopology(), TvMode),
        })
        {
            DisplayConfigPlan plan = DisplayConfigPlanner.Plan(topology, Targets, profile);
            Assert.NotEmpty(plan.Attempts);
            foreach (DisplayPlannedPath path in plan.Attempts.SelectMany(attempt => attempt.Paths))
            {
                Assert.Equal(path.Refresh.IsSpecified, path.ScanLineOrdering != DisplayConfigPlanner.ScanLineUnspecified);
                Assert.NotEqual(0u, path.Scaling);
            }

            // The last variant leaves every mode to Windows.
            Assert.All(plan.Attempts[^1].Paths, path => Assert.Null(path.TargetModeOfPath));
        }
    }

    [Fact]
    public void A_monitor_that_is_switched_on_never_takes_the_source_of_a_monitor_that_stays_on()
    {
        // The SAMSUNG comes first in the profile, but the TCL is on now and keeps source 0.
        DisplayMonitorConfig[] profile =
        [
            new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, true, false, 3840, 0, 3840, 2160, 60, 0),
            new(TclPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120, 0),
        ];

        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(DeskTopology(), Targets, profile);

        DisplayConfigAttempt first = plan.Attempts[0];
        Assert.Equal(0u, first.Sources[PathOf(first, Tcl).SourceIndex].Source.SourceId);
        Assert.Equal(2u, first.Sources[PathOf(first, Samsung).SourceIndex].Source.SourceId);
        Assert.NotNull(PathOf(first, Tcl).TargetModeOfPath);
    }

    [Fact]
    public void Saved_monitors_are_found_again_after_the_adapter_luid_changed_at_a_reboot()
    {
        const long OtherBoot = 0x0000_0001_0000_7E11L;
        DisplayLiveTarget[] rebooted = [.. Targets.Select(target => target with { Key = target.Key with { Adapter = OtherBoot } })];
        IReadOnlyList<DisplayPathSnapshot> topology =
        [
            .. DeskTopology().Select(path => path with
            {
                Source = path.Source with { Adapter = OtherBoot },
                Target = path.Target with { Adapter = OtherBoot },
            }),
        ];

        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(topology, rebooted, DeskMode);

        Assert.Null(plan.Problem);
        Assert.Equal([8453u, 8449u], plan.Monitors.Select(monitor => monitor.Target.Key.TargetId).ToArray());
        Assert.All(plan.Monitors, monitor => Assert.Equal(OtherBoot, monitor.Target.Key.Adapter));
    }

    [Fact]
    public void A_monitor_that_is_not_connected_is_reported_by_name()
    {
        DisplayLiveTarget[] withoutSamsung = [.. Targets.Where(target => target.Key != Samsung)];
        IReadOnlyList<DisplayPathSnapshot> topology = [.. DeskTopology().Where(path => path.Target != Samsung)];

        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(topology, withoutSamsung, TvMode);

        Assert.Equal("The monitor 'SAMSUNG' is not connected.", plan.Problem);
        Assert.Empty(plan.Attempts);
    }

    [Fact]
    public void A_rotated_target_mode_is_compared_in_both_orientations_but_an_upright_one_only_as_saved()
    {
        var panel = new DisplayTargetModeSnapshot(1920, 1080, DellRate);

        Assert.True(DisplayConfigPlanner.FitsTargetMode(panel, DeskMode[1]));
        Assert.True(DisplayConfigPlanner.FitsTargetMode(panel, DeskMode[1] with { Width = 1080, Height = 1920 }));
        Assert.False(DisplayConfigPlanner.FitsTargetMode(panel, DeskMode[1] with { Width = 1080, Height = 1920, Rotation = 0 }));
        Assert.False(DisplayConfigPlanner.FitsTargetMode(panel, DeskMode[1] with { RefreshRateHz = 60 }));
    }

    [Theory]
    [InlineData(119.982, 59_991u, 500u, 120u, 1u)]
    [InlineData(59.94, 2_997u, 50u, 60_000u, 1_001u)]
    [InlineData(23.976, 2_997u, 125u, 24_000u, 1_001u)]
    [InlineData(144.0, 144u, 1u, 144u, 1u)]
    public void Refresh_rates_have_an_exact_and_a_broadcast_form(double hertz, uint exactNumerator, uint exactDenominator, uint standardNumerator, uint standardDenominator)
    {
        Assert.Equal(new DisplayRefreshRate(exactNumerator, exactDenominator), DisplayRefreshRate.FromHertz(hertz));
        Assert.Equal(new DisplayRefreshRate(standardNumerator, standardDenominator), DisplayRefreshRate.Standard(hertz));
        Assert.Equal(hertz, DisplayRefreshRate.FromHertz(hertz).Hertz, 3);
    }

    [Fact]
    public void A_rate_that_is_not_positive_leaves_the_choice_to_windows()
    {
        Assert.False(DisplayRefreshRate.FromHertz(0).IsSpecified);
        Assert.False(DisplayRefreshRate.Standard(double.NaN).IsSpecified);
        Assert.False(DisplayRefreshRate.WholeHertz(-1).IsSpecified);
    }

    [Fact]
    public void A_win32_error_keeps_the_localized_text_and_adds_its_number_and_name()
    {
        Assert.Equal(
            "Falscher Parameter (Win32 error 87, ERROR_INVALID_PARAMETER)",
            DisplayConfigPlanner.DescribeWin32Error(87, "Falscher Parameter."));
        Assert.Equal("Unknown error (Win32 error 1234)", DisplayConfigPlanner.DescribeWin32Error(1234, null));
    }

    [Fact]
    public void The_description_of_a_variant_names_every_value_that_is_handed_to_windows()
    {
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(TvTopology(), Targets, DeskMode);

        string text = plan.Attempts[0].Describe();

        Assert.Contains("'DELL AW2518HF' (target 8449 on source", text, StringComparison.Ordinal);
        Assert.Contains("1920x1080 at 3840,116, rotation 270", text, StringComparison.Ordinal);
        Assert.Contains("refresh 59991/500 (119.982 Hz), scan line 1, scaling 128", text, StringComparison.Ordinal);
    }

    private static DisplayPlannedPath PathOf(DisplayConfigAttempt attempt, DisplayTargetKey target) =>
        Assert.Single(attempt.Paths, path => path.Target == target);

    /// <summary>The live topology of <c>/api/v1/displays/current</c>: the TCL on source 0, the turned DELL on source 1, the SAMSUNG off.</summary>
    private static List<DisplayPathSnapshot> DeskTopology()
    {
        List<DisplayPathSnapshot> paths =
        [
            new(new DisplaySourceKey(Gpu, 0), Tcl, true, 0, DisplayConfigPlanner.ScalingIdentity, TclRate, DisplayConfigPlanner.ScanLineProgressive,
                new DisplaySourceModeSnapshot(3840, 2160, 0, 0, DisplayConfigPlanner.PixelFormat32Bpp), new DisplayTargetModeSnapshot(3840, 2160, TclRate)),
            new(new DisplaySourceKey(Gpu, 1), Dell, true, 270, DisplayConfigPlanner.ScalingIdentity, DellRate, DisplayConfigPlanner.ScanLineProgressive,
                new DisplaySourceModeSnapshot(1920, 1080, 3840, 116, DisplayConfigPlanner.PixelFormat32Bpp), new DisplayTargetModeSnapshot(1920, 1080, DellRate)),
        ];
        AddInactive(paths);
        return paths;
    }

    /// <summary>The topology after "tvmode": only the SAMSUNG is on, on source 0.</summary>
    private static List<DisplayPathSnapshot> TvTopology()
    {
        List<DisplayPathSnapshot> paths =
        [
            new(new DisplaySourceKey(Gpu, 0), Samsung, true, 0, DisplayConfigPlanner.ScalingIdentity, SamsungRate, DisplayConfigPlanner.ScanLineProgressive,
                new DisplaySourceModeSnapshot(3840, 2160, 0, 0, DisplayConfigPlanner.PixelFormat32Bpp), new DisplayTargetModeSnapshot(3840, 2160, SamsungRate)),
        ];
        AddInactive(paths);
        return paths;
    }

    /// <summary>QDC_ALL_PATHS also lists every other source (four per adapter) for every target, inactive and without modes.</summary>
    private static void AddInactive(List<DisplayPathSnapshot> paths)
    {
        foreach (DisplayTargetKey target in new[] { Tcl, Dell, Samsung })
        {
            for (uint source = 0; source < 4; source++)
            {
                var key = new DisplaySourceKey(Gpu, source);
                if (!paths.Any(path => path.Source == key && path.Target == target))
                {
                    paths.Add(new DisplayPathSnapshot(key, target, false, 0, 0, DisplayRefreshRate.Unspecified, DisplayConfigPlanner.ScanLineUnspecified));
                }
            }
        }
    }
}
