using System.Globalization;
using System.Text;
using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.SessionHost.Actions;

/// <summary>The identity of an output while the PC runs: the packed adapter LUID and the target id.</summary>
/// <param name="Adapter">The packed adapter LUID.</param>
/// <param name="TargetId">The target id.</param>
public readonly record struct DisplayTargetKey(long Adapter, uint TargetId);

/// <summary>The identity of a display source (a desktop surface of the graphics adapter) while the PC runs.</summary>
/// <param name="Adapter">The packed adapter LUID.</param>
/// <param name="SourceId">The source id.</param>
public readonly record struct DisplaySourceKey(long Adapter, uint SourceId);

/// <summary>A refresh rate as the CCD API stores it (<c>DISPLAYCONFIG_RATIONAL</c>); 0/0 lets Windows choose.</summary>
/// <param name="Numerator">The numerator.</param>
/// <param name="Denominator">The denominator.</param>
public readonly record struct DisplayRefreshRate(uint Numerator, uint Denominator)
{
    /// <summary>The rate that leaves the choice to Windows (0/0).</summary>
    public static DisplayRefreshRate Unspecified => default;

    /// <summary>True unless the rate is 0/0 (or otherwise unusable).</summary>
    public bool IsSpecified => Numerator != 0 && Denominator != 0;

    /// <summary>The rate in hertz, rounded to three decimals like the live topology reports it.</summary>
    public double Hertz => Denominator == 0 ? 0 : Math.Round((double)Numerator / Denominator, 3, MidpointRounding.AwayFromZero);

    /// <summary>The rate with a precision of a thousandth hertz, as saved in a profile (119.982 becomes 59991/500).</summary>
    /// <param name="hertz">The rate in hertz.</param>
    /// <returns>The rate; unspecified for a rate that is not positive.</returns>
    public static DisplayRefreshRate FromHertz(double hertz)
    {
        return IsUsable(hertz) ? Reduce((uint)Math.Round(hertz * 1000, MidpointRounding.AwayFromZero), 1000) : Unspecified;
    }

    /// <summary>The nearest whole rate (119.982 becomes 120/1).</summary>
    /// <param name="hertz">The rate in hertz.</param>
    /// <returns>The rate; unspecified for a rate that is not positive.</returns>
    public static DisplayRefreshRate WholeHertz(double hertz)
    {
        return IsUsable(hertz) ? new DisplayRefreshRate((uint)Math.Max(1, Math.Round(hertz, MidpointRounding.AwayFromZero)), 1) : Unspecified;
    }

    /// <summary>
    /// The nearest broadcast rate: a whole rate or its NTSC variant N×1000/1001, whichever is closer (59.94 becomes 60000/1001, 119.982 becomes
    /// 120/1). Graphics drivers list these rates exactly, while a rate saved with three decimals is only close to them.
    /// </summary>
    /// <param name="hertz">The rate in hertz.</param>
    /// <returns>The rate; unspecified for a rate that is not positive.</returns>
    public static DisplayRefreshRate Standard(double hertz)
    {
        if (!IsUsable(hertz))
        {
            return Unspecified;
        }

        DisplayRefreshRate whole = WholeHertz(hertz);
        var ntsc = new DisplayRefreshRate(whole.Numerator * 1000, 1001);
        return Math.Abs(ntsc.Exact - hertz) < Math.Abs(whole.Exact - hertz) ? ntsc : whole;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return IsSpecified
            ? string.Create(CultureInfo.InvariantCulture, $"{Numerator}/{Denominator} ({Hertz} Hz)")
            : "chosen by Windows";
    }

    private double Exact => Denominator == 0 ? 0 : (double)Numerator / Denominator;

    private static bool IsUsable(double hertz) => hertz is > 0 and < 100_000;

    private static DisplayRefreshRate Reduce(uint numerator, uint denominator)
    {
        uint a = numerator;
        uint b = denominator;
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a <= 1 ? new DisplayRefreshRate(numerator, denominator) : new DisplayRefreshRate(numerator / a, denominator / a);
    }
}

/// <summary>The source mode of an active path: the desktop surface of a monitor.</summary>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="X">The left edge on the desktop.</param>
/// <param name="Y">The top edge on the desktop.</param>
/// <param name="PixelFormat">The <c>DISPLAYCONFIG_PIXELFORMAT</c>.</param>
public sealed record DisplaySourceModeSnapshot(int Width, int Height, int X, int Y, uint PixelFormat);

/// <summary>The target mode of an active path: the signal that the monitor receives.</summary>
/// <param name="ActiveWidth">The visible width of the signal, in the orientation of the panel.</param>
/// <param name="ActiveHeight">The visible height of the signal, in the orientation of the panel.</param>
/// <param name="VSync">The exact vertical refresh rate.</param>
public sealed record DisplayTargetModeSnapshot(int ActiveWidth, int ActiveHeight, DisplayRefreshRate VSync);

/// <summary>A path (source to target) as <c>QueryDisplayConfig(QDC_ALL_PATHS)</c> returns it, without the native structs.</summary>
/// <param name="Source">The source.</param>
/// <param name="Target">The target.</param>
/// <param name="Active">Whether the path is active.</param>
/// <param name="Rotation">The rotation in degrees (0, 90, 180, 270).</param>
/// <param name="Scaling">The <c>DISPLAYCONFIG_SCALING</c>; zero when Windows reports none.</param>
/// <param name="Refresh">The refresh rate of the path.</param>
/// <param name="ScanLineOrdering">The <c>DISPLAYCONFIG_SCANLINE_ORDERING</c>.</param>
/// <param name="SourceMode">The source mode of an active path.</param>
/// <param name="TargetMode">The target mode of an active path.</param>
public sealed record DisplayPathSnapshot(
    DisplaySourceKey Source,
    DisplayTargetKey Target,
    bool Active,
    int Rotation,
    uint Scaling,
    DisplayRefreshRate Refresh,
    uint ScanLineOrdering,
    DisplaySourceModeSnapshot? SourceMode = null,
    DisplayTargetModeSnapshot? TargetMode = null);

/// <summary>A connected output as the graphics driver describes it; the adapter is only valid until the next reboot.</summary>
/// <param name="Key">The adapter and target id.</param>
/// <param name="DevicePath">The monitor device path.</param>
/// <param name="FriendlyName">The monitor name.</param>
/// <param name="EdidManufacturerId">The EDID manufacturer id.</param>
/// <param name="EdidProductCodeId">The EDID product code id.</param>
/// <param name="HdrSupported">Whether the output can show HDR.</param>
/// <param name="HdrEnabled">Whether HDR is on.</param>
public sealed record DisplayLiveTarget(
    DisplayTargetKey Key,
    string DevicePath,
    string FriendlyName,
    ushort EdidManufacturerId,
    ushort EdidProductCodeId,
    bool HdrSupported = false,
    bool HdrEnabled = false);

/// <summary>A monitor of a profile and the live output that shows it.</summary>
/// <param name="Config">The saved monitor.</param>
/// <param name="Target">The live output.</param>
public sealed record DisplayResolvedMonitor(DisplayMonitorConfig Config, DisplayLiveTarget Target);

/// <summary>A source mode that an attempt hands to <c>SetDisplayConfig</c>.</summary>
/// <param name="Source">The source.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="X">The left edge; the primary monitor is at 0,0.</param>
/// <param name="Y">The top edge.</param>
/// <param name="PixelFormat">The <c>DISPLAYCONFIG_PIXELFORMAT</c>.</param>
public sealed record DisplayPlannedSource(DisplaySourceKey Source, int Width, int Height, int X, int Y, uint PixelFormat);

/// <summary>An active path that an attempt hands to <c>SetDisplayConfig</c>.</summary>
/// <param name="PathIndex">The index of the path in the queried topology.</param>
/// <param name="SourceIndex">The index of its source mode in <see cref="DisplayConfigAttempt.Sources"/>.</param>
/// <param name="Target">The target.</param>
/// <param name="FriendlyName">The monitor name, for messages.</param>
/// <param name="Rotation">The rotation in degrees.</param>
/// <param name="Scaling">The <c>DISPLAYCONFIG_SCALING</c>.</param>
/// <param name="Refresh">The refresh rate of the path; unspecified lets Windows choose.</param>
/// <param name="ScanLineOrdering">The <c>DISPLAYCONFIG_SCANLINE_ORDERING</c>; unspecified exactly when the refresh rate is.</param>
/// <param name="TargetModeOfPath">The index of the active path whose target mode is kept; null lets Windows choose the target mode.</param>
public sealed record DisplayPlannedPath(
    int PathIndex,
    int SourceIndex,
    DisplayTargetKey Target,
    string FriendlyName,
    int Rotation,
    uint Scaling,
    DisplayRefreshRate Refresh,
    uint ScanLineOrdering,
    int? TargetModeOfPath);

/// <summary>One variant of a topology that is offered to Windows; the variants are tried in order until Windows accepts one.</summary>
/// <param name="Name">What the variant changes, for messages and the log.</param>
/// <param name="Sources">The source modes.</param>
/// <param name="Paths">The active paths.</param>
public sealed record DisplayConfigAttempt(string Name, IReadOnlyList<DisplayPlannedSource> Sources, IReadOnlyList<DisplayPlannedPath> Paths)
{
    /// <summary>Every value that is handed to Windows, for the log.</summary>
    /// <returns>One line per path.</returns>
    public string Describe()
    {
        var text = new StringBuilder();
        foreach (DisplayPlannedPath path in Paths)
        {
            DisplayPlannedSource source = Sources[path.SourceIndex];
            text.Append(CultureInfo.InvariantCulture, $"'{path.FriendlyName}' (target {path.Target.TargetId} on source {source.Source.SourceId}): ")
                .Append(CultureInfo.InvariantCulture, $"{source.Width}x{source.Height} at {source.X},{source.Y}, rotation {path.Rotation}, ")
                .Append(CultureInfo.InvariantCulture, $"refresh {path.Refresh}, scan line {path.ScanLineOrdering}, scaling {path.Scaling}, ")
                .Append(path.TargetModeOfPath is null ? "target mode chosen by Windows" : "current target mode kept")
                .Append("; ");
        }

        return text.ToString().TrimEnd(' ', ';');
    }
}

/// <summary>The outcome of <see cref="DisplayConfigPlanner.Plan"/>.</summary>
/// <param name="Monitors">The enabled monitors of the profile with their live outputs.</param>
/// <param name="Attempts">The variants to offer to Windows, best first.</param>
/// <param name="Problem">Why the profile cannot be applied at all; the attempts are empty then.</param>
public sealed record DisplayConfigPlan(IReadOnlyList<DisplayResolvedMonitor> Monitors, IReadOnlyList<DisplayConfigAttempt> Attempts, string? Problem = null);

/// <summary>
/// Turns a saved display profile into the paths and modes of <c>SetDisplayConfig</c> (PLAN.md S11, D-054, T727). It has no native calls,
/// so the rules are tested everywhere; <see cref="WindowsDisplayConfig"/> only translates the plan into the native structs.
/// <list type="bullet">
/// <item>A saved monitor is mapped to a live output by device path, then EDID ids with the target id, then friendly name.</item>
/// <item>A monitor that is on now keeps its source; a monitor that is switched on takes a source that no active path uses, so it never
/// takes the source of a monitor that stays on.</item>
/// <item>The current target mode is kept when it has the wanted size and rate. A rotated monitor is compared in both orientations: Windows
/// reports the target mode in the orientation of the panel, so a monitor turned by 270° still has a 1920×1080 signal.</item>
/// <item>A path with a refresh rate but no target mode has a progressive scan line ordering; one with 0/0 has an unspecified one, as
/// <c>SetDisplayConfig</c> requires. A path that is switched on asks for the scaling that Windows prefers.</item>
/// <item>The variants go from the exact rates (the live rational of the path when the rate did not change) over broadcast rates (N/1 or
/// N×1000/1001) and whole rates to rates and modes that Windows chooses; when a monitor is rotated, all of them are repeated with the
/// width and height of its source swapped.</item>
/// </list>
/// </summary>
public static class DisplayConfigPlanner
{
    /// <summary><c>DISPLAYCONFIG_SCANLINE_ORDERING_UNSPECIFIED</c>.</summary>
    public const uint ScanLineUnspecified = 0;

    /// <summary><c>DISPLAYCONFIG_SCANLINE_ORDERING_PROGRESSIVE</c>.</summary>
    public const uint ScanLineProgressive = 1;

    /// <summary><c>DISPLAYCONFIG_SCALING_IDENTITY</c>.</summary>
    public const uint ScalingIdentity = 1;

    /// <summary><c>DISPLAYCONFIG_SCALING_PREFERRED</c>: the scaling saved for the path, else the default of the computer.</summary>
    public const uint ScalingPreferred = 128;

    /// <summary><c>DISPLAYCONFIG_PIXELFORMAT_32BPP</c>.</summary>
    public const uint PixelFormat32Bpp = 4;

    /// <summary>Two rates closer than this (in hertz) are the same rate.</summary>
    public const double RateTolerance = 0.05;

    private enum RateStrategy
    {
        Exact,
        Standard,
        Whole,
        ChosenByWindows,
        ModesChosenByWindows,
    }

    /// <summary>Plans the variants of a profile for the live topology.</summary>
    /// <param name="paths">All paths of the live topology (<c>QDC_ALL_PATHS</c>).</param>
    /// <param name="targets">The connected outputs.</param>
    /// <param name="wanted">The monitors of the profile.</param>
    /// <returns>The plan.</returns>
    public static DisplayConfigPlan Plan(IReadOnlyList<DisplayPathSnapshot> paths, IReadOnlyCollection<DisplayLiveTarget> targets, IReadOnlyList<DisplayMonitorConfig> wanted)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(wanted);

        // 1. Map the saved monitors to the live outputs; the adapter LUID of a saved monitor is never trusted.
        var usedTargets = new HashSet<DisplayTargetKey>();
        var resolved = new List<DisplayResolvedMonitor>();
        foreach (DisplayMonitorConfig config in wanted.Where(monitor => monitor.Enabled))
        {
            DisplayLiveTarget? target = ResolveTarget(config, targets, usedTargets);
            if (target is null)
            {
                return new DisplayConfigPlan(resolved, [], $"The monitor '{config.FriendlyName}' is not connected.");
            }

            usedTargets.Add(target.Key);
            resolved.Add(new DisplayResolvedMonitor(config, target));
        }

        if (resolved.Count == 0)
        {
            return new DisplayConfigPlan(resolved, [], "At least one monitor must stay enabled.");
        }

        // 2. Monitors of one clone group show one picture, so they share one source; every other monitor needs a source of its own.
        List<List<DisplayResolvedMonitor>> groups =
        [
            .. resolved.Where(item => item.Config.CloneGroup is null).Select(item => new List<DisplayResolvedMonitor> { item }),
            .. resolved.Where(item => item.Config.CloneGroup is not null).GroupBy(item => item.Config.CloneGroup).Select(group => group.ToList()),
        ];

        (DisplaySourceKey Source, int[] Paths)[]? assignment = AssignSources(paths, groups, out string? problem);
        if (assignment is null)
        {
            return new DisplayConfigPlan(resolved, [], problem);
        }

        // 3. The variants, best first; identical ones are offered once.
        DisplayMonitorConfig origin = resolved[Math.Max(0, resolved.FindIndex(item => item.Config.Primary))].Config;
        bool[] orientations = resolved.Any(item => IsQuarterTurn(item.Config.Rotation)) ? [false, true] : [false];
        var attempts = new List<DisplayConfigAttempt>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (bool swapRotated in orientations)
        {
            foreach (RateStrategy strategy in Enum.GetValues<RateStrategy>())
            {
                DisplayConfigAttempt attempt = BuildAttempt(paths, groups, assignment, origin, strategy, swapRotated);
                if (seen.Add(attempt.Describe()))
                {
                    attempts.Add(attempt);
                }
            }
        }

        return new DisplayConfigPlan(resolved, attempts);
    }

    /// <summary>
    /// Finds the live output of a saved monitor: by device path, then by EDID manufacturer and product with the target id, then by friendly
    /// name. A live output is handed out only once.
    /// </summary>
    /// <param name="wanted">The saved monitor.</param>
    /// <param name="targets">The live outputs.</param>
    /// <param name="used">The outputs that were handed out already; the match is not added.</param>
    /// <returns>The live output, or null when the monitor is not connected.</returns>
    public static DisplayLiveTarget? ResolveTarget(DisplayMonitorConfig wanted, IReadOnlyCollection<DisplayLiveTarget> targets, ISet<DisplayTargetKey> used)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(used);

        DisplayLiveTarget? match = targets.FirstOrDefault(target => !used.Contains(target.Key)
            && string.Equals(target.DevicePath, wanted.DevicePath, StringComparison.OrdinalIgnoreCase));
        match ??= targets.FirstOrDefault(target => !used.Contains(target.Key)
            && target.EdidManufacturerId == wanted.EdidManufacturerId
            && target.EdidProductCodeId == wanted.EdidProductCodeId
            && target.Key.TargetId == wanted.TargetId);
        match ??= targets.FirstOrDefault(target => !used.Contains(target.Key)
            && wanted.FriendlyName.Length > 0
            && string.Equals(target.FriendlyName, wanted.FriendlyName, StringComparison.OrdinalIgnoreCase));
        return match;
    }

    /// <summary>
    /// Whether the current target mode of a monitor can be kept for a saved monitor: same size (for a monitor turned by 90° or 270° in
    /// either orientation) and, when the profile names one, the same refresh rate.
    /// </summary>
    /// <param name="mode">The current target mode.</param>
    /// <param name="config">The saved monitor.</param>
    /// <returns>True when the mode fits.</returns>
    public static bool FitsTargetMode(DisplayTargetModeSnapshot mode, DisplayMonitorConfig config)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(config);

        bool size = (mode.ActiveWidth == config.Width && mode.ActiveHeight == config.Height)
            || (IsQuarterTurn(config.Rotation) && mode.ActiveWidth == config.Height && mode.ActiveHeight == config.Width);
        bool rate = !(config.RefreshRateHz > 0) || Math.Abs(mode.VSync.Hertz - config.RefreshRateHz) < RateTolerance;
        return size && rate;
    }

    /// <summary>A Win32 error with its number and name, so that a localized system text ("Falscher Parameter.") can still be looked up.</summary>
    /// <param name="code">The Win32 error code.</param>
    /// <param name="systemMessage">The text of the system, in the language of the user.</param>
    /// <returns>For example <c>Falscher Parameter (Win32 error 87, ERROR_INVALID_PARAMETER)</c>.</returns>
    public static string DescribeWin32Error(int code, string? systemMessage)
    {
        string? name = code switch
        {
            5 => "ERROR_ACCESS_DENIED",
            31 => "ERROR_GEN_FAILURE",
            50 => "ERROR_NOT_SUPPORTED",
            87 => "ERROR_INVALID_PARAMETER",
            122 => "ERROR_INSUFFICIENT_BUFFER",
            1610 => "ERROR_BAD_CONFIGURATION",
            _ => null,
        };
        string text = string.IsNullOrWhiteSpace(systemMessage) ? "Unknown error" : systemMessage.Trim().TrimEnd('.');
        return name is null
            ? string.Create(CultureInfo.InvariantCulture, $"{text} (Win32 error {code})")
            : string.Create(CultureInfo.InvariantCulture, $"{text} (Win32 error {code}, {name})");
    }

    /// <summary>True for 90° and 270°: the monitor stands upright.</summary>
    /// <param name="degrees">The rotation.</param>
    /// <returns>True for a quarter turn.</returns>
    public static bool IsQuarterTurn(int degrees) => degrees is 90 or 270;

    private static DisplayConfigAttempt BuildAttempt(
        IReadOnlyList<DisplayPathSnapshot> paths,
        List<List<DisplayResolvedMonitor>> groups,
        (DisplaySourceKey Source, int[] Paths)[] assignment,
        DisplayMonitorConfig origin,
        RateStrategy strategy,
        bool swapRotated)
    {
        var sources = new List<DisplayPlannedSource>(groups.Count);
        var planned = new List<DisplayPlannedPath>();
        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            List<DisplayResolvedMonitor> group = groups[groupIndex];
            DisplayMonitorConfig lead = group[0].Config;
            int leadActive = FindActivePath(paths, group[0].Target.Key);
            uint pixelFormat = leadActive >= 0 && paths[leadActive].SourceMode is { PixelFormat: > 0 } current ? current.PixelFormat : PixelFormat32Bpp;
            bool swap = swapRotated && IsQuarterTurn(lead.Rotation);

            // The primary monitor sits at 0,0 of the desktop; every position is moved so that it does.
            sources.Add(new DisplayPlannedSource(
                assignment[groupIndex].Source,
                swap ? lead.Height : lead.Width,
                swap ? lead.Width : lead.Height,
                lead.X - origin.X,
                lead.Y - origin.Y,
                pixelFormat));

            for (int member = 0; member < group.Count; member++)
            {
                DisplayResolvedMonitor monitor = group[member];
                planned.Add(PlanPath(paths, monitor, assignment[groupIndex].Paths[member], groupIndex, strategy));
            }
        }

        string name = strategy switch
        {
            RateStrategy.Exact => "exact refresh rates",
            RateStrategy.Standard => "broadcast refresh rates",
            RateStrategy.Whole => "whole refresh rates",
            RateStrategy.ChosenByWindows => "refresh rates chosen by Windows",
            _ => "modes chosen by Windows",
        };
        return new DisplayConfigAttempt(swapRotated ? name + " with the size of rotated monitors swapped" : name, sources, planned);
    }

    private static DisplayPlannedPath PlanPath(IReadOnlyList<DisplayPathSnapshot> paths, DisplayResolvedMonitor monitor, int pathIndex, int sourceIndex, RateStrategy strategy)
    {
        DisplayMonitorConfig config = monitor.Config;
        int active = FindActivePath(paths, monitor.Target.Key);
        DisplayPathSnapshot? live = active >= 0 ? paths[active] : null;
        int rotation = config.Rotation is 90 or 180 or 270 ? config.Rotation : 0;

        // The mode that the monitor has now is kept when it already has the wanted size and refresh rate: that is exactly what the
        // driver offers, so the rate is never rounded.
        if (strategy != RateStrategy.ModesChosenByWindows && live?.TargetMode is { } mode && FitsTargetMode(mode, config))
        {
            return new DisplayPlannedPath(
                pathIndex,
                sourceIndex,
                monitor.Target.Key,
                monitor.Target.FriendlyName,
                rotation,
                live.Scaling != 0 ? live.Scaling : ScalingIdentity,
                mode.VSync,
                live.ScanLineOrdering != ScanLineUnspecified ? live.ScanLineOrdering : ScanLineProgressive,
                active);
        }

        DisplayRefreshRate refresh = strategy switch
        {
            RateStrategy.Exact => live is { Refresh.IsSpecified: true } && Math.Abs(live.Refresh.Hertz - config.RefreshRateHz) < RateTolerance
                ? live.Refresh
                : DisplayRefreshRate.FromHertz(config.RefreshRateHz),
            RateStrategy.Standard => DisplayRefreshRate.Standard(config.RefreshRateHz),
            RateStrategy.Whole => DisplayRefreshRate.WholeHertz(config.RefreshRateHz),
            _ => DisplayRefreshRate.Unspecified,
        };

        // SetDisplayConfig fails with ERROR_INVALID_PARAMETER for a rate without a scan line ordering and for 0/0 with one.
        uint scanLine = !refresh.IsSpecified
            ? ScanLineUnspecified
            : live is { ScanLineOrdering: not ScanLineUnspecified } ? live.ScanLineOrdering : ScanLineProgressive;
        return new DisplayPlannedPath(
            pathIndex,
            sourceIndex,
            monitor.Target.Key,
            monitor.Target.FriendlyName,
            rotation,
            ScalingPreferred,
            refresh,
            scanLine,
            null);
    }

    private static (DisplaySourceKey Source, int[] Paths)[]? AssignSources(
        IReadOnlyList<DisplayPathSnapshot> paths,
        List<List<DisplayResolvedMonitor>> groups,
        out string? problem)
    {
        problem = null;
        var result = new (DisplaySourceKey Source, int[] Paths)?[groups.Count];
        var used = new HashSet<DisplaySourceKey>();
        var activeSources = new HashSet<DisplaySourceKey>(paths.Where(path => path.Active).Select(path => path.Source));

        // First every monitor that is on now keeps its source, so that a monitor that is switched on cannot take it away.
        for (int index = 0; index < groups.Count; index++)
        {
            int active = FindActivePath(paths, groups[index][0].Target.Key);
            if (active >= 0 && !used.Contains(paths[active].Source) && TryMembers(paths, groups[index], paths[active].Source, out int[] members))
            {
                result[index] = (paths[active].Source, members);
                used.Add(paths[active].Source);
            }
        }

        // Then the others take a source that nothing shows now, and only then one that a monitor that is switched off gives up.
        for (int index = 0; index < groups.Count; index++)
        {
            if (result[index] is not null)
            {
                continue;
            }

            DisplayTargetKey lead = groups[index][0].Target.Key;
            IEnumerable<DisplaySourceKey> candidates = paths
                .Where(path => path.Target == lead)
                .Select(path => path.Source)
                .Distinct()
                .Where(source => !used.Contains(source))
                .OrderBy(source => activeSources.Contains(source))
                .ThenBy(source => source.Adapter)
                .ThenBy(source => source.SourceId);
            foreach (DisplaySourceKey source in candidates)
            {
                if (TryMembers(paths, groups[index], source, out int[] members))
                {
                    result[index] = (source, members);
                    used.Add(source);
                    break;
                }
            }

            if (result[index] is null)
            {
                problem = $"The monitor '{groups[index][0].Config.FriendlyName}' cannot be connected to a free display source.";
                return null;
            }
        }

        return [.. result.Select(item => item!.Value)];
    }

    private static bool TryMembers(IReadOnlyList<DisplayPathSnapshot> paths, List<DisplayResolvedMonitor> group, DisplaySourceKey source, out int[] members)
    {
        members = new int[group.Count];
        for (int member = 0; member < group.Count; member++)
        {
            int match = -1;
            for (int index = 0; index < paths.Count && match < 0; index++)
            {
                if (paths[index].Target == group[member].Target.Key && paths[index].Source == source)
                {
                    match = index;
                }
            }

            if (match < 0)
            {
                return false;
            }

            members[member] = match;
        }

        return true;
    }

    private static int FindActivePath(IReadOnlyList<DisplayPathSnapshot> paths, DisplayTargetKey target)
    {
        for (int index = 0; index < paths.Count; index++)
        {
            if (paths[index].Active && paths[index].Target == target)
            {
                return index;
            }
        }

        return -1;
    }
}
