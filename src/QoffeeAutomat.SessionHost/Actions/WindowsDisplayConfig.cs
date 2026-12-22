using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;

namespace QoffeeAutomat.SessionHost.Actions;

/// <summary>The outcome of <see cref="IDisplayConfigService.Query"/>.</summary>
/// <param name="Supported">False when the display configuration cannot be read in this session.</param>
/// <param name="Monitors">All monitors that the graphics driver knows, enabled or not.</param>
/// <param name="Error">Why the query failed; absent on success.</param>
public sealed record DisplayQueryOutcome(bool Supported, IReadOnlyList<DisplayMonitorLive> Monitors, string? Error = null);

/// <summary>The outcome of <see cref="IDisplayConfigService.Apply"/>.</summary>
/// <param name="Success">Whether the configuration was valid (validate only) or applied.</param>
/// <param name="Message">What happened, or why it failed.</param>
/// <param name="ErrorCode">A QoffeeLink error code when it failed.</param>
public sealed record DisplayApplyOutcome(bool Success, string Message, string? ErrorCode = null);

/// <summary>Reads and changes the monitor topology of the session (PLAN.md S11, D-054, T727).</summary>
public interface IDisplayConfigService
{
    /// <summary>Reads the topology.</summary>
    /// <returns>The monitors.</returns>
    DisplayQueryOutcome Query();

    /// <summary>Checks or applies a topology.</summary>
    /// <param name="monitors">The wanted monitors; saved adapter-independent ids are mapped to the live outputs.</param>
    /// <param name="validateOnly">True only asks Windows whether it accepts the topology.</param>
    /// <returns>The outcome.</returns>
    DisplayApplyOutcome Apply(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly);
}

/// <summary>
/// The monitor topology through the Windows CCD API (<c>QueryDisplayConfig</c>, <c>SetDisplayConfig</c>, <c>DisplayConfigGetDeviceInfo</c>
/// and <c>DisplayConfigSetDeviceInfo</c>, PLAN.md S11, D-054, T727). A profile never stores adapter LUIDs, which change at every boot:
/// <see cref="Apply"/> reads all paths first and lets <see cref="DisplayConfigPlanner"/> map each saved monitor to a live (adapter, target)
/// pair and plan the variants of the topology, best first. Each variant is checked with <c>SDC_VALIDATE</c> and the first one that Windows
/// accepts is applied with <c>SDC_SAVE_TO_DATABASE</c>; DPI scale and HDR are set afterwards. Every rejected variant is logged with all
/// the values that were handed to Windows and the Win32 error code. Only the human check of T727 exercises the native calls.
/// </summary>
public sealed class WindowsDisplayConfig : IDisplayConfigService
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const int QueryAttempts = 5;
    private static readonly int[] DpiValues = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    private readonly ISessionHostLog _log;

    /// <summary>Creates the service.</summary>
    /// <param name="log">The diagnostics log; null logs nothing.</param>
    public WindowsDisplayConfig(ISessionHostLog? log = null)
    {
        _log = log ?? NullSessionHostLog.Instance;
    }

    /// <inheritdoc />
    public DisplayQueryOutcome Query()
    {
        try
        {
            return QueryCore();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            string reason = Describe(exception);
            _log.Warning("Display configuration: the topology could not be read: " + reason);
            return new DisplayQueryOutcome(false, [], reason);
        }
    }

    /// <inheritdoc />
    public DisplayApplyOutcome Apply(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        try
        {
            return ApplyCore(monitors, validateOnly);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            string reason = Describe(exception);
            _log.Warning("Display configuration: failed: " + reason);
            return new DisplayApplyOutcome(false, reason, ErrorCodes.Internal);
        }
    }

    private static string Describe(Exception exception)
    {
        return exception is Win32Exception native
            ? DisplayConfigPlanner.DescribeWin32Error(native.NativeErrorCode, native.Message)
            : exception.Message;
    }

    private static DisplayQueryOutcome QueryCore()
    {
        Topology topology = ReadTopology(DisplayConfigNative.QdcAllPaths);
        IReadOnlyDictionary<DisplayTargetKey, DisplayLiveTarget> targets = ReadTargets(topology);

        var monitors = new List<DisplayMonitorLive>();
        var cloneGroups = new Dictionary<(long Adapter, uint Source), int>();
        var activeTargets = new HashSet<DisplayTargetKey>();
        int rightEdge = 0;

        foreach (DisplayLiveTarget target in targets.Values)
        {
            int index = FindActivePath(topology, target.Key);
            if (index < 0)
            {
                continue;
            }

            DisplayConfigPathInfo path = topology.Paths[index];
            uint sourceIndex = path.SourceInfo.ModeInfoIdx;
            if (sourceIndex >= topology.Modes.Length || topology.Modes[sourceIndex].InfoType != DisplayConfigNative.ModeInfoTypeSource)
            {
                continue;
            }

            DisplayConfigSourceMode source = topology.Modes[sourceIndex].SourceMode;
            (int? dpi, IReadOnlyList<int> scales) = ReadDpi(path.SourceInfo.AdapterId, path.SourceInfo.Id);
            (long Adapter, uint Source) sourceKey = (Pack(path.SourceInfo.AdapterId), path.SourceInfo.Id);
            int sharing = topology.Paths.Count(other => IsActive(other) && Pack(other.SourceInfo.AdapterId) == sourceKey.Adapter && other.SourceInfo.Id == sourceKey.Source);
            int? cloneGroup = null;
            if (sharing > 1)
            {
                if (!cloneGroups.TryGetValue(sourceKey, out int number))
                {
                    number = cloneGroups.Count + 1;
                    cloneGroups[sourceKey] = number;
                }

                cloneGroup = number;
            }

            activeTargets.Add(target.Key);
            rightEdge = Math.Max(rightEdge, source.Position.X + (int)source.Width);
            monitors.Add(new DisplayMonitorLive(
                target.DevicePath,
                target.FriendlyName,
                target.Key.TargetId,
                target.EdidManufacturerId,
                target.EdidProductCodeId,
                Enabled: true,
                Primary: source.Position.X == 0 && source.Position.Y == 0,
                X: source.Position.X,
                Y: source.Position.Y,
                Width: (int)source.Width,
                Height: (int)source.Height,
                RefreshRateHz: ToHertz(path.TargetInfo.RefreshRate),
                Rotation: ToDegrees(path.TargetInfo.Rotation),
                DpiScalePercent: dpi,
                HdrEnabled: target.HdrSupported ? target.HdrEnabled : null,
                CloneGroup: cloneGroup,
                SupportedDpiScales: scales,
                HdrSupported: target.HdrSupported));
        }

        // A monitor that is off has no mode of its own: its preferred mode is offered, placed to the right of the desktop.
        foreach (DisplayLiveTarget target in targets.Values.Where(target => !activeTargets.Contains(target.Key)))
        {
            (int width, int height, double hertz) = ReadPreferredMode(target);
            monitors.Add(new DisplayMonitorLive(
                target.DevicePath,
                target.FriendlyName,
                target.Key.TargetId,
                target.EdidManufacturerId,
                target.EdidProductCodeId,
                Enabled: false,
                Primary: false,
                X: rightEdge,
                Y: 0,
                Width: width,
                Height: height,
                RefreshRateHz: hertz,
                Rotation: 0,
                DpiScalePercent: null,
                HdrEnabled: target.HdrSupported ? target.HdrEnabled : null,
                CloneGroup: null,
                SupportedDpiScales: [],
                HdrSupported: target.HdrSupported));
            rightEdge += width;
        }

        IReadOnlyList<DisplayMonitorLive> ordered =
        [
            .. monitors.OrderByDescending(monitor => monitor.Enabled).ThenBy(monitor => monitor.X).ThenBy(monitor => monitor.Y).ThenBy(monitor => monitor.TargetId),
        ];
        return new DisplayQueryOutcome(true, ordered);
    }

    private DisplayApplyOutcome ApplyCore(IReadOnlyList<DisplayMonitorConfig> wanted, bool validateOnly)
    {
        string action = validateOnly ? "validate" : "apply";
        Topology topology = ReadTopology(DisplayConfigNative.QdcAllPaths);
        IReadOnlyList<DisplayPathSnapshot> snapshots = ToSnapshots(topology);
        IReadOnlyDictionary<DisplayTargetKey, DisplayLiveTarget> targets = ReadTargets(topology);

        // 1. Map the saved monitors to the live outputs and plan the variants (DisplayConfigPlanner).
        DisplayConfigPlan plan = DisplayConfigPlanner.Plan(snapshots, [.. targets.Values], wanted);
        if (plan.Problem is not null)
        {
            _log.Warning($"Display configuration: cannot {action}: {plan.Problem}");
            return new DisplayApplyOutcome(false, plan.Problem, ErrorCodes.InvalidVars);
        }

        _log.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Display configuration: {action} {plan.Monitors.Count} monitor(s) ({string.Join(", ", plan.Monitors.Select(item => "'" + item.Target.FriendlyName + "'"))}) with up to {plan.Attempts.Count} variant(s); live topology: {snapshots.Count(path => path.Active)} active path(s), {targets.Count} connected output(s)."));

        // 2. Windows validates every variant first, so that a configuration that it refuses cannot leave the screens dark.
        uint supplied = DisplayConfigNative.SdcUseSuppliedDisplayConfig | DisplayConfigNative.SdcAllowChanges;
        int lastError = ErrorSuccess;
        bool lastFailedToApply = false;
        for (int index = 0; index < plan.Attempts.Count; index++)
        {
            DisplayConfigAttempt attempt = plan.Attempts[index];
            string variant = string.Create(CultureInfo.InvariantCulture, $"variant {index + 1}/{plan.Attempts.Count} ({attempt.Name})");
            (DisplayConfigPathInfo[] paths, DisplayConfigModeInfo[] modes) = BuildNative(topology, attempt);
            int validation = DisplayConfigNative.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, DisplayConfigNative.SdcValidate | supplied);
            if (validation != ErrorSuccess)
            {
                lastError = validation;
                lastFailedToApply = false;
                _log.Warning($"Display configuration: Windows rejected {variant}: {DescribeError(validation)}. Values: {attempt.Describe()}");
                continue;
            }

            if (validateOnly)
            {
                _log.Info($"Display configuration: Windows accepts {variant}. Values: {attempt.Describe()}");
                return new DisplayApplyOutcome(true, index == 0 ? "The display configuration is valid." : $"The display configuration is valid with {attempt.Name}.");
            }

            int applied = DisplayConfigNative.SetDisplayConfig(
                (uint)paths.Length,
                paths,
                (uint)modes.Length,
                modes,
                DisplayConfigNative.SdcApply | DisplayConfigNative.SdcSaveToDatabase | supplied);
            if (applied != ErrorSuccess)
            {
                lastError = applied;
                lastFailedToApply = true;
                _log.Warning($"Display configuration: Windows validated but could not apply {variant}: {DescribeError(applied)}. Values: {attempt.Describe()}");
                continue;
            }

            _log.Info($"Display configuration: applied {variant}. Values: {attempt.Describe()}");

            // 3. DPI scale and HDR are separate settings; they are applied to what is active now and a failure only adds a note.
            List<string> notes = ApplyScaleAndHdr(plan.Monitors);
            if (index > 0)
            {
                notes.Insert(0, $"Windows accepted it only with {attempt.Name}.");
            }

            if (notes.Count > 0)
            {
                _log.Info("Display configuration: " + string.Join(' ', notes));
            }

            return new DisplayApplyOutcome(true, notes.Count == 0 ? "The display configuration was applied." : "The display configuration was applied; " + string.Join(' ', notes));
        }

        string reason = DescribeError(lastError);
        string tried = string.Create(
            CultureInfo.InvariantCulture,
            $"{plan.Attempts.Count} variant(s) were tried, from exact refresh rates to modes chosen by Windows; the session helper log (sessionhost.log) lists the values of each.");
        return lastFailedToApply
            ? new DisplayApplyOutcome(false, $"Windows could not apply the display configuration: {reason}. {tried}", ErrorCodes.Internal)
            : new DisplayApplyOutcome(false, $"Windows does not accept this display configuration: {reason}. {tried}", ErrorCodes.InvalidVars);
    }

    private static string DescribeError(int code) => DisplayConfigPlanner.DescribeWin32Error(code, new Win32Exception(code).Message);

    /// <summary>The paths of the live topology without the native structs, for <see cref="DisplayConfigPlanner"/>.</summary>
    private static List<DisplayPathSnapshot> ToSnapshots(Topology topology)
    {
        var snapshots = new List<DisplayPathSnapshot>(topology.Paths.Length);
        foreach (DisplayConfigPathInfo path in topology.Paths)
        {
            bool active = IsActive(path);
            DisplaySourceModeSnapshot? sourceMode = null;
            DisplayTargetModeSnapshot? targetMode = null;
            if (active)
            {
                uint sourceIndex = path.SourceInfo.ModeInfoIdx;
                if (sourceIndex < topology.Modes.Length && topology.Modes[sourceIndex].InfoType == DisplayConfigNative.ModeInfoTypeSource)
                {
                    DisplayConfigSourceMode source = topology.Modes[sourceIndex].SourceMode;
                    sourceMode = new DisplaySourceModeSnapshot((int)source.Width, (int)source.Height, source.Position.X, source.Position.Y, source.PixelFormat);
                }

                uint targetIndex = path.TargetInfo.ModeInfoIdx;
                if (targetIndex < topology.Modes.Length && topology.Modes[targetIndex].InfoType == DisplayConfigNative.ModeInfoTypeTarget)
                {
                    DisplayConfigVideoSignalInfo signal = topology.Modes[targetIndex].TargetMode.TargetVideoSignalInfo;
                    targetMode = new DisplayTargetModeSnapshot((int)signal.ActiveSize.Cx, (int)signal.ActiveSize.Cy, ToRate(signal.VSyncFreq));
                }
            }

            snapshots.Add(new DisplayPathSnapshot(
                new DisplaySourceKey(Pack(path.SourceInfo.AdapterId), path.SourceInfo.Id),
                KeyOf(path.TargetInfo),
                active,
                ToDegrees(path.TargetInfo.Rotation),
                path.TargetInfo.Scaling,
                ToRate(path.TargetInfo.RefreshRate),
                path.TargetInfo.ScanLineOrdering,
                sourceMode,
                targetMode));
        }

        return snapshots;
    }

    /// <summary>Translates a planned variant into the native paths and modes; the paths are copies of the queried ones.</summary>
    private static (DisplayConfigPathInfo[] Paths, DisplayConfigModeInfo[] Modes) BuildNative(Topology topology, DisplayConfigAttempt attempt)
    {
        var modes = new List<DisplayConfigModeInfo>(attempt.Sources.Count + attempt.Paths.Count);
        var sourceModeIndexes = new uint[attempt.Sources.Count];
        for (int index = 0; index < attempt.Sources.Count; index++)
        {
            DisplayPlannedSource source = attempt.Sources[index];
            sourceModeIndexes[index] = (uint)modes.Count;
            modes.Add(new DisplayConfigModeInfo
            {
                InfoType = DisplayConfigNative.ModeInfoTypeSource,
                Id = source.Source.SourceId,
                AdapterId = Unpack(source.Source.Adapter),
                SourceMode = new DisplayConfigSourceMode
                {
                    Width = (uint)source.Width,
                    Height = (uint)source.Height,
                    PixelFormat = source.PixelFormat,
                    Position = new PointL { X = source.X, Y = source.Y },
                },
            });
        }

        var paths = new DisplayConfigPathInfo[attempt.Paths.Count];
        for (int index = 0; index < attempt.Paths.Count; index++)
        {
            DisplayPlannedPath planned = attempt.Paths[index];
            DisplayConfigPathInfo path = topology.Paths[planned.PathIndex];
            path.Flags |= DisplayConfigNative.PathActive;
            path.SourceInfo.ModeInfoIdx = sourceModeIndexes[planned.SourceIndex];
            path.TargetInfo.Rotation = ToRotation(planned.Rotation);
            path.TargetInfo.Scaling = planned.Scaling;
            path.TargetInfo.RefreshRate = new DisplayConfigRational { Numerator = planned.Refresh.Numerator, Denominator = planned.Refresh.Denominator };
            path.TargetInfo.ScanLineOrdering = planned.ScanLineOrdering;
            path.TargetInfo.ModeInfoIdx = DisplayConfigNative.ModeIndexInvalid;
            if (planned.TargetModeOfPath is int kept)
            {
                uint modeIndex = topology.Paths[kept].TargetInfo.ModeInfoIdx;
                if (modeIndex < topology.Modes.Length && topology.Modes[modeIndex].InfoType == DisplayConfigNative.ModeInfoTypeTarget)
                {
                    path.TargetInfo.ModeInfoIdx = (uint)modes.Count;
                    modes.Add(topology.Modes[modeIndex]);
                }
            }

            paths[index] = path;
        }

        return (paths, [.. modes]);
    }

    private static List<string> ApplyScaleAndHdr(IReadOnlyList<DisplayResolvedMonitor> resolved)
    {
        var notes = new List<string>();
        Topology active = ReadTopology(DisplayConfigNative.QdcOnlyActivePaths);
        foreach ((DisplayMonitorConfig config, DisplayLiveTarget target) in resolved)
        {
            int index = FindActivePath(active, target.Key);
            if (index < 0)
            {
                continue;
            }

            DisplayConfigPathInfo path = active.Paths[index];
            double hertz = ToHertz(path.TargetInfo.RefreshRate);
            if (config.RefreshRateHz > 0 && hertz > 0 && Math.Abs(hertz - config.RefreshRateHz) >= DisplayConfigPlanner.RateTolerance)
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"'{target.FriendlyName}' runs at {hertz} Hz instead of {config.RefreshRateHz} Hz."));
            }

            if (config.DpiScalePercent is { } percent && !TrySetDpi(path.SourceInfo.AdapterId, path.SourceInfo.Id, percent))
            {
                notes.Add($"The DPI scale of '{target.FriendlyName}' could not be set to {percent} %.");
            }

            if (config.HdrEnabled is { } hdr)
            {
                (bool supported, bool enabled) = ReadAdvancedColor(target.Key);
                if (supported && enabled != hdr && !TrySetAdvancedColor(target.Key, hdr))
                {
                    notes.Add($"HDR of '{target.FriendlyName}' could not be switched {(hdr ? "on" : "off")}.");
                }
            }
        }

        return notes;
    }

    private static Topology ReadTopology(uint flags)
    {
        for (int attempt = 0; attempt < QueryAttempts; attempt++)
        {
            int sizes = DisplayConfigNative.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
            if (sizes != ErrorSuccess)
            {
                throw new Win32Exception(sizes);
            }

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            int result = DisplayConfigNative.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == ErrorInsufficientBuffer)
            {
                // The topology changed between the two calls.
                continue;
            }

            if (result != ErrorSuccess)
            {
                throw new Win32Exception(result);
            }

            return new Topology(paths[..(int)pathCount], modes[..(int)modeCount]);
        }

        throw new InvalidOperationException("The display topology kept changing while it was read.");
    }

    private static Dictionary<DisplayTargetKey, DisplayLiveTarget> ReadTargets(Topology topology)
    {
        var targets = new Dictionary<DisplayTargetKey, DisplayLiveTarget>();
        foreach (DisplayConfigPathInfo path in topology.Paths)
        {
            DisplayTargetKey key = KeyOf(path.TargetInfo);
            if (path.TargetInfo.TargetAvailable == 0 || targets.ContainsKey(key))
            {
                continue;
            }

            var name = new DisplayConfigTargetDeviceName
            {
                Header = Header(DisplayConfigNative.TypeGetTargetName, Marshal.SizeOf<DisplayConfigTargetDeviceName>(), path.TargetInfo.AdapterId, path.TargetInfo.Id),
            };
            if (DisplayConfigNative.GetTargetName(ref name) != ErrorSuccess)
            {
                continue;
            }

            string friendly = string.IsNullOrWhiteSpace(name.MonitorFriendlyDeviceName) ? "Generic monitor" : name.MonitorFriendlyDeviceName;
            bool edidValid = (name.Flags & DisplayConfigNative.TargetNameEdidIdsValid) != 0;
            (bool hdrSupported, bool hdrEnabled) = ReadAdvancedColor(key, path.TargetInfo.AdapterId);
            targets[key] = new DisplayLiveTarget(
                key,
                name.MonitorDevicePath,
                friendly,
                edidValid ? name.EdidManufactureId : (ushort)0,
                edidValid ? name.EdidProductCodeId : (ushort)0,
                hdrSupported,
                hdrEnabled);
        }

        return targets;
    }

    private static (bool Supported, bool Enabled) ReadAdvancedColor(DisplayTargetKey key, Luid? adapter = null)
    {
        var request = new DisplayConfigGetAdvancedColorInfo
        {
            Header = Header(DisplayConfigNative.TypeGetAdvancedColorInfo, Marshal.SizeOf<DisplayConfigGetAdvancedColorInfo>(), adapter ?? Unpack(key.Adapter), key.TargetId),
        };
        if (DisplayConfigNative.GetAdvancedColorInfo(ref request) != ErrorSuccess)
        {
            return (false, false);
        }

        return ((request.Value & DisplayConfigNative.AdvancedColorSupported) != 0, (request.Value & DisplayConfigNative.AdvancedColorEnabled) != 0);
    }

    private static bool TrySetAdvancedColor(DisplayTargetKey key, bool enable)
    {
        var request = new DisplayConfigSetAdvancedColorState
        {
            Header = Header(DisplayConfigNative.TypeSetAdvancedColorState, Marshal.SizeOf<DisplayConfigSetAdvancedColorState>(), Unpack(key.Adapter), key.TargetId),
            Value = enable ? 1u : 0u,
        };
        return DisplayConfigNative.SetAdvancedColorState(ref request) == ErrorSuccess;
    }

    private static (int? Percent, IReadOnlyList<int> Supported) ReadDpi(Luid adapter, uint sourceId)
    {
        var request = new DisplayConfigGetDpiScale
        {
            Header = Header(DisplayConfigNative.TypeGetDpiScale, Marshal.SizeOf<DisplayConfigGetDpiScale>(), adapter, sourceId),
        };
        if (DisplayConfigNative.GetDpiScale(ref request) != ErrorSuccess)
        {
            return (null, []);
        }

        // The values are relative to the scale that Windows recommends: the recommended one is at index -MinScaleRel of the table.
        int recommended = -request.MinScaleRel;
        int current = recommended + request.CurScaleRel;
        int last = recommended + request.MaxScaleRel;
        if (recommended < 0 || current < 0 || last >= DpiValues.Length || current > last)
        {
            return (null, []);
        }

        return (DpiValues[current], DpiValues[..(last + 1)]);
    }

    private static bool TrySetDpi(Luid adapter, uint sourceId, int percent)
    {
        var query = new DisplayConfigGetDpiScale
        {
            Header = Header(DisplayConfigNative.TypeGetDpiScale, Marshal.SizeOf<DisplayConfigGetDpiScale>(), adapter, sourceId),
        };
        int wanted = Array.IndexOf(DpiValues, percent);
        if (wanted < 0 || DisplayConfigNative.GetDpiScale(ref query) != ErrorSuccess)
        {
            return false;
        }

        int recommended = -query.MinScaleRel;
        int relative = wanted - recommended;
        if (relative < query.MinScaleRel || relative > query.MaxScaleRel)
        {
            return false;
        }

        if (relative == query.CurScaleRel)
        {
            return true;
        }

        var request = new DisplayConfigSetDpiScale
        {
            Header = Header(DisplayConfigNative.TypeSetDpiScale, Marshal.SizeOf<DisplayConfigSetDpiScale>(), adapter, sourceId),
            ScaleRel = relative,
        };
        return DisplayConfigNative.SetDpiScale(ref request) == ErrorSuccess;
    }

    private static (int Width, int Height, double Hertz) ReadPreferredMode(DisplayLiveTarget target)
    {
        var request = new DisplayConfigTargetPreferredMode
        {
            Header = Header(DisplayConfigNative.TypeGetTargetPreferredMode, Marshal.SizeOf<DisplayConfigTargetPreferredMode>(), Unpack(target.Key.Adapter), target.Key.TargetId),
        };
        if (DisplayConfigNative.GetTargetPreferredMode(ref request) != ErrorSuccess || request.Width == 0 || request.Height == 0)
        {
            return (1920, 1080, 60);
        }

        double hertz = ToHertz(request.TargetMode.TargetVideoSignalInfo.VSyncFreq);
        return ((int)request.Width, (int)request.Height, hertz > 0 ? hertz : 60);
    }

    private static DisplayConfigDeviceInfoHeader Header(int type, int size, Luid adapter, uint id)
    {
        return new DisplayConfigDeviceInfoHeader { Type = type, Size = (uint)size, AdapterId = adapter, Id = id };
    }

    private static int FindActivePath(Topology topology, DisplayTargetKey key)
    {
        return Array.FindIndex(topology.Paths, path => IsActive(path) && KeyOf(path.TargetInfo) == key);
    }

    private static bool IsActive(DisplayConfigPathInfo path) => (path.Flags & DisplayConfigNative.PathActive) != 0;

    private static DisplayTargetKey KeyOf(DisplayConfigPathTargetInfo target) => new(Pack(target.AdapterId), target.Id);

    private static long Pack(Luid luid) => ((long)luid.HighPart << 32) | luid.LowPart;

    private static Luid Unpack(long packed) => new() { LowPart = (uint)(packed & 0xFFFFFFFF), HighPart = (int)(packed >> 32) };

    private static double ToHertz(DisplayConfigRational rate)
    {
        return rate.Denominator == 0 ? 0 : Math.Round((double)rate.Numerator / rate.Denominator, 3, MidpointRounding.AwayFromZero);
    }

    private static DisplayRefreshRate ToRate(DisplayConfigRational rate) => new(rate.Numerator, rate.Denominator);

    private static int ToDegrees(uint rotation)
    {
        return rotation switch
        {
            DisplayConfigNative.RotationRotate90 => 90,
            DisplayConfigNative.RotationRotate180 => 180,
            DisplayConfigNative.RotationRotate270 => 270,
            _ => 0,
        };
    }

    private static uint ToRotation(int degrees)
    {
        return degrees switch
        {
            90 => DisplayConfigNative.RotationRotate90,
            180 => DisplayConfigNative.RotationRotate180,
            270 => DisplayConfigNative.RotationRotate270,
            _ => DisplayConfigNative.RotationIdentity,
        };
    }

    private sealed record Topology(DisplayConfigPathInfo[] Paths, DisplayConfigModeInfo[] Modes);
}

#pragma warning disable CS0649 // The native structs are filled by the display driver, not by this code.

/// <summary>An adapter locally unique id.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Luid
{
    internal uint LowPart;
    internal int HighPart;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigRational
{
    internal uint Numerator;
    internal uint Denominator;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathSourceInfo
{
    internal Luid AdapterId;
    internal uint Id;
    internal uint ModeInfoIdx;
    internal uint StatusFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathTargetInfo
{
    internal Luid AdapterId;
    internal uint Id;
    internal uint ModeInfoIdx;
    internal uint OutputTechnology;
    internal uint Rotation;
    internal uint Scaling;
    internal DisplayConfigRational RefreshRate;
    internal uint ScanLineOrdering;
    internal uint TargetAvailable;
    internal uint StatusFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathInfo
{
    internal DisplayConfigPathSourceInfo SourceInfo;
    internal DisplayConfigPathTargetInfo TargetInfo;
    internal uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfig2DRegion
{
    internal uint Cx;
    internal uint Cy;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigVideoSignalInfo
{
    internal ulong PixelRate;
    internal DisplayConfigRational HSyncFreq;
    internal DisplayConfigRational VSyncFreq;
    internal DisplayConfig2DRegion ActiveSize;
    internal DisplayConfig2DRegion TotalSize;
    internal uint VideoStandard;
    internal uint ScanLineOrdering;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigTargetMode
{
    internal DisplayConfigVideoSignalInfo TargetVideoSignalInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PointL
{
    internal int X;
    internal int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigSourceMode
{
    internal uint Width;
    internal uint Height;
    internal uint PixelFormat;
    internal PointL Position;
}

/// <summary>DISPLAYCONFIG_MODE_INFO: a header and a union of the target mode, the source mode and the desktop image (the last one is not used).</summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
internal struct DisplayConfigModeInfo
{
    [FieldOffset(0)]
    internal uint InfoType;

    [FieldOffset(4)]
    internal uint Id;

    [FieldOffset(8)]
    internal Luid AdapterId;

    [FieldOffset(16)]
    internal DisplayConfigTargetMode TargetMode;

    [FieldOffset(16)]
    internal DisplayConfigSourceMode SourceMode;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigDeviceInfoHeader
{
    internal int Type;
    internal uint Size;
    internal Luid AdapterId;
    internal uint Id;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DisplayConfigTargetDeviceName
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal uint Flags;
    internal uint OutputTechnology;
    internal ushort EdidManufactureId;
    internal ushort EdidProductCodeId;
    internal uint ConnectorInstance;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
    internal string MonitorFriendlyDeviceName;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    internal string MonitorDevicePath;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigTargetPreferredMode
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal uint Width;
    internal uint Height;
    internal DisplayConfigTargetMode TargetMode;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigGetAdvancedColorInfo
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal uint Value;
    internal uint ColorEncoding;
    internal uint BitsPerColorChannel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigSetAdvancedColorState
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal uint Value;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigGetDpiScale
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal int MinScaleRel;
    internal int CurScaleRel;
    internal int MaxScaleRel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigSetDpiScale
{
    internal DisplayConfigDeviceInfoHeader Header;
    internal int ScaleRel;
}

#pragma warning restore CS0649

/// <summary>The constants and imports of the CCD API in <c>user32.dll</c> (the DPI scale calls are undocumented types -3 and -4).</summary>
internal static class DisplayConfigNative
{
    internal const uint QdcAllPaths = 0x00000001;
    internal const uint QdcOnlyActivePaths = 0x00000002;

    internal const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    internal const uint SdcValidate = 0x00000040;
    internal const uint SdcApply = 0x00000080;
    internal const uint SdcSaveToDatabase = 0x00000200;
    internal const uint SdcAllowChanges = 0x00000400;

    internal const uint PathActive = 0x00000001;
    internal const uint ModeInfoTypeSource = 1;
    internal const uint ModeInfoTypeTarget = 2;
    internal const uint ModeIndexInvalid = 0xFFFFFFFF;
    internal const uint PixelFormat32Bpp = 4;
    internal const uint ScalingIdentity = 1;
    internal const uint RotationIdentity = 1;
    internal const uint RotationRotate90 = 2;
    internal const uint RotationRotate180 = 3;
    internal const uint RotationRotate270 = 4;
    internal const uint TargetNameEdidIdsValid = 0x00000004;
    internal const uint AdvancedColorSupported = 0x00000001;
    internal const uint AdvancedColorEnabled = 0x00000002;

    internal const int TypeGetTargetName = 2;
    internal const int TypeGetTargetPreferredMode = 3;
    internal const int TypeGetAdvancedColorInfo = 9;
    internal const int TypeSetAdvancedColorState = 10;
    internal const int TypeGetDpiScale = -3;
    internal const int TypeSetDpiScale = -4;

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        [Out] DisplayConfigPathInfo[] paths,
        ref uint modeCount,
        [Out] DisplayConfigModeInfo[] modes,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int SetDisplayConfig(
        uint pathCount,
        [In] DisplayConfigPathInfo[] paths,
        uint modeCount,
        [In] DisplayConfigModeInfo[] modes,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int GetTargetName(ref DisplayConfigTargetDeviceName request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int GetTargetPreferredMode(ref DisplayConfigTargetPreferredMode request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int GetAdvancedColorInfo(ref DisplayConfigGetAdvancedColorInfo request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int SetAdvancedColorState(ref DisplayConfigSetAdvancedColorState request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int GetDpiScale(ref DisplayConfigGetDpiScale request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int SetDpiScale(ref DisplayConfigSetDpiScale request);
}
