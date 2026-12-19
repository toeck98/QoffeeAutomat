using System.ComponentModel;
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
/// <see cref="Apply"/> reads all paths first and maps each saved monitor to a live (adapter, target) pair by its device path, then by its
/// EDID ids with the target id, then by its friendly name, which is what <c>DisplayConfig -UpdateAdapterIds</c> does. It asks Windows to
/// validate the result with <c>SDC_VALIDATE</c> before it applies it with <c>SDC_SAVE_TO_DATABASE</c>, and sets DPI scale and HDR afterwards.
/// Only the human check of T727 exercises the native calls.
/// </summary>
public sealed class WindowsDisplayConfig : IDisplayConfigService
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const int QueryAttempts = 5;
    private static readonly int[] DpiValues = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    /// <inheritdoc />
    public DisplayQueryOutcome Query()
    {
        try
        {
            return QueryCore();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return new DisplayQueryOutcome(false, [], exception.Message);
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
            return new DisplayApplyOutcome(false, exception.Message, ErrorCodes.Internal);
        }
    }

    /// <summary>
    /// Finds the live output of a saved monitor: by device path, then by EDID manufacturer and product with the target id, then by friendly
    /// name. A live output is handed out only once.
    /// </summary>
    /// <param name="wanted">The saved monitor.</param>
    /// <param name="targets">The live outputs.</param>
    /// <param name="used">The outputs that were handed out already; the match is not added.</param>
    /// <returns>The live output, or null when the monitor is not connected.</returns>
    internal static LiveTarget? ResolveTarget(DisplayMonitorConfig wanted, IReadOnlyCollection<LiveTarget> targets, ISet<DisplayTargetKey> used)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(used);

        LiveTarget? match = targets.FirstOrDefault(target => !used.Contains(target.Key)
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

    private static DisplayQueryOutcome QueryCore()
    {
        Topology topology = ReadTopology(DisplayConfigNative.QdcAllPaths);
        IReadOnlyDictionary<DisplayTargetKey, LiveTarget> targets = ReadTargets(topology);

        var monitors = new List<DisplayMonitorLive>();
        var cloneGroups = new Dictionary<(long Adapter, uint Source), int>();
        var activeTargets = new HashSet<DisplayTargetKey>();
        int rightEdge = 0;

        foreach (LiveTarget target in targets.Values)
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
        foreach (LiveTarget target in targets.Values.Where(target => !activeTargets.Contains(target.Key)))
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

    private static DisplayApplyOutcome ApplyCore(IReadOnlyList<DisplayMonitorConfig> wanted, bool validateOnly)
    {
        Topology topology = ReadTopology(DisplayConfigNative.QdcAllPaths);
        IReadOnlyDictionary<DisplayTargetKey, LiveTarget> targets = ReadTargets(topology);

        // 1. Map the saved monitors to the live outputs; the adapter LUID of a saved monitor is never trusted.
        var used = new HashSet<DisplayTargetKey>();
        var resolved = new List<(DisplayMonitorConfig Config, LiveTarget Target)>();
        foreach (DisplayMonitorConfig config in wanted.Where(monitor => monitor.Enabled))
        {
            LiveTarget? target = ResolveTarget(config, [.. targets.Values], used);
            if (target is null)
            {
                return new DisplayApplyOutcome(false, $"The monitor '{config.FriendlyName}' is not connected.", ErrorCodes.InvalidVars);
            }

            used.Add(target.Key);
            resolved.Add((config, target));
        }

        if (resolved.Count == 0)
        {
            return new DisplayApplyOutcome(false, "At least one monitor must stay enabled.", ErrorCodes.InvalidVars);
        }

        // 2. Build the active paths and the modes from the paths that Windows offers.
        (DisplayConfigPathInfo[] paths, DisplayConfigModeInfo[] modes, string? problem) = BuildConfiguration(topology, resolved);
        if (problem is not null)
        {
            return new DisplayApplyOutcome(false, problem, ErrorCodes.InvalidVars);
        }

        // 3. Windows validates first, so that a configuration that it refuses cannot leave the screens dark.
        uint supplied = DisplayConfigNative.SdcUseSuppliedDisplayConfig | DisplayConfigNative.SdcAllowChanges;
        int validation = DisplayConfigNative.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, DisplayConfigNative.SdcValidate | supplied);
        if (validation != ErrorSuccess)
        {
            return new DisplayApplyOutcome(false, "Windows does not accept this display configuration: " + new Win32Exception(validation).Message, ErrorCodes.InvalidVars);
        }

        if (validateOnly)
        {
            return new DisplayApplyOutcome(true, "The display configuration is valid.");
        }

        int applied = DisplayConfigNative.SetDisplayConfig(
            (uint)paths.Length,
            paths,
            (uint)modes.Length,
            modes,
            DisplayConfigNative.SdcApply | DisplayConfigNative.SdcSaveToDatabase | supplied);
        if (applied != ErrorSuccess)
        {
            return new DisplayApplyOutcome(false, "Windows could not apply the display configuration: " + new Win32Exception(applied).Message, ErrorCodes.Internal);
        }

        // 4. DPI scale and HDR are separate settings; they are applied to what is active now and a failure only adds a note.
        List<string> notes = ApplyScaleAndHdr(resolved);
        return new DisplayApplyOutcome(true, notes.Count == 0 ? "The display configuration was applied." : "The display configuration was applied; " + string.Join(' ', notes));
    }

    private static (DisplayConfigPathInfo[] Paths, DisplayConfigModeInfo[] Modes, string? Problem) BuildConfiguration(
        Topology topology,
        List<(DisplayMonitorConfig Config, LiveTarget Target)> resolved)
    {
        // Monitors of one clone group show one picture, so they share one source; every other monitor needs a source of its own.
        List<List<(DisplayMonitorConfig Config, LiveTarget Target)>> groups =
        [
            .. resolved.Where(item => item.Config.CloneGroup is null).Select(item => new List<(DisplayMonitorConfig, LiveTarget)> { item }),
            .. resolved.Where(item => item.Config.CloneGroup is not null).GroupBy(item => item.Config.CloneGroup).Select(group => group.ToList()),
        ];

        // The primary monitor sits at 0,0 of the desktop; every position is moved so that it does.
        DisplayMonitorConfig origin = resolved[Math.Max(0, resolved.FindIndex(item => item.Config.Primary))].Config;

        var usedSources = new HashSet<(long Adapter, uint Source)>();
        var paths = new List<DisplayConfigPathInfo>();
        var modes = new List<DisplayConfigModeInfo>();

        foreach (List<(DisplayMonitorConfig Config, LiveTarget Target)> group in groups)
        {
            (DisplayConfigPathInfo Path, int Index)[]? chosen = ChooseSource(topology, group, usedSources);
            if (chosen is null)
            {
                return ([], [], $"The monitor '{group[0].Config.FriendlyName}' cannot be connected to a free display source.");
            }

            DisplayMonitorConfig lead = group[0].Config;
            DisplayConfigPathInfo first = chosen[0].Path;
            DisplayConfigSourceMode previous = FindActiveSourceMode(topology, group[0].Target.Key) ?? default;
            var sourceMode = new DisplayConfigSourceMode
            {
                Width = (uint)lead.Width,
                Height = (uint)lead.Height,
                PixelFormat = previous.PixelFormat == 0 ? DisplayConfigNative.PixelFormat32Bpp : previous.PixelFormat,
                Position = new PointL { X = lead.X - origin.X, Y = lead.Y - origin.Y },
            };
            uint sourceIndex = (uint)modes.Count;
            modes.Add(new DisplayConfigModeInfo
            {
                InfoType = DisplayConfigNative.ModeInfoTypeSource,
                Id = first.SourceInfo.Id,
                AdapterId = first.SourceInfo.AdapterId,
                SourceMode = sourceMode,
            });
            usedSources.Add((Pack(first.SourceInfo.AdapterId), first.SourceInfo.Id));

            for (int member = 0; member < group.Count; member++)
            {
                DisplayMonitorConfig config = group[member].Config;
                DisplayConfigPathInfo path = chosen[member].Path;
                path.Flags |= DisplayConfigNative.PathActive;
                path.SourceInfo.ModeInfoIdx = sourceIndex;
                path.TargetInfo.Rotation = ToRotation(config.Rotation);
                path.TargetInfo.RefreshRate = ToRational(config.RefreshRateHz);
                path.TargetInfo.Scaling = path.TargetInfo.Scaling == 0 ? DisplayConfigNative.ScalingIdentity : path.TargetInfo.Scaling;
                path.TargetInfo.ModeInfoIdx = DisplayConfigNative.ModeIndexInvalid;

                // The mode that the monitor has now is kept when it already has the wanted size and refresh rate; otherwise Windows
                // chooses the best mode for the source size and the refresh rate of the path (SDC_ALLOW_CHANGES).
                if (TryKeepTargetMode(topology, group[member].Target.Key, config, out DisplayConfigModeInfo targetMode))
                {
                    path.TargetInfo.ModeInfoIdx = (uint)modes.Count;
                    modes.Add(targetMode);
                }

                paths.Add(path);
            }
        }

        return ([.. paths], [.. modes], null);
    }

    private static (DisplayConfigPathInfo Path, int Index)[]? ChooseSource(
        Topology topology,
        List<(DisplayMonitorConfig Config, LiveTarget Target)> group,
        HashSet<(long Adapter, uint Source)> usedSources)
    {
        IEnumerable<int> candidates = Enumerable.Range(0, topology.Paths.Length)
            .Where(index => KeyOf(topology.Paths[index].TargetInfo) == group[0].Target.Key)
            .OrderByDescending(index => IsActive(topology.Paths[index]))
            .ThenBy(index => topology.Paths[index].SourceInfo.Id);

        foreach (int index in candidates)
        {
            DisplayConfigPathInfo lead = topology.Paths[index];
            (long Adapter, uint Source) source = (Pack(lead.SourceInfo.AdapterId), lead.SourceInfo.Id);
            if (usedSources.Contains(source))
            {
                continue;
            }

            var chosen = new (DisplayConfigPathInfo Path, int Index)[group.Count];
            chosen[0] = (lead, index);
            bool complete = true;
            for (int member = 1; member < group.Count && complete; member++)
            {
                int match = Array.FindIndex(topology.Paths, path => KeyOf(path.TargetInfo) == group[member].Target.Key
                    && Pack(path.SourceInfo.AdapterId) == source.Adapter
                    && path.SourceInfo.Id == source.Source);
                if (match < 0)
                {
                    complete = false;
                }
                else
                {
                    chosen[member] = (topology.Paths[match], match);
                }
            }

            if (complete)
            {
                return chosen;
            }
        }

        return null;
    }

    private static bool TryKeepTargetMode(Topology topology, DisplayTargetKey key, DisplayMonitorConfig config, out DisplayConfigModeInfo mode)
    {
        mode = default;
        int index = FindActivePath(topology, key);
        if (index < 0)
        {
            return false;
        }

        DisplayConfigPathInfo path = topology.Paths[index];
        uint modeIndex = path.TargetInfo.ModeInfoIdx;
        if (modeIndex >= topology.Modes.Length || topology.Modes[modeIndex].InfoType != DisplayConfigNative.ModeInfoTypeTarget)
        {
            return false;
        }

        DisplayConfigModeInfo existing = topology.Modes[modeIndex];
        bool rotated = config.Rotation is 90 or 270;
        uint activeWidth = (uint)(rotated ? config.Height : config.Width);
        uint activeHeight = (uint)(rotated ? config.Width : config.Height);
        DisplayConfigVideoSignalInfo signal = existing.TargetMode.TargetVideoSignalInfo;
        if (signal.ActiveSize.Cx != activeWidth
            || signal.ActiveSize.Cy != activeHeight
            || Math.Abs(ToHertz(signal.VSyncFreq) - config.RefreshRateHz) >= 0.5)
        {
            return false;
        }

        mode = existing;
        return true;
    }

    private static List<string> ApplyScaleAndHdr(List<(DisplayMonitorConfig Config, LiveTarget Target)> resolved)
    {
        var notes = new List<string>();
        Topology active = ReadTopology(DisplayConfigNative.QdcOnlyActivePaths);
        foreach ((DisplayMonitorConfig config, LiveTarget target) in resolved)
        {
            int index = FindActivePath(active, target.Key);
            if (index < 0)
            {
                continue;
            }

            DisplayConfigPathInfo path = active.Paths[index];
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

    private static Dictionary<DisplayTargetKey, LiveTarget> ReadTargets(Topology topology)
    {
        var targets = new Dictionary<DisplayTargetKey, LiveTarget>();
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
            targets[key] = new LiveTarget(
                key,
                path.TargetInfo.AdapterId,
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

    private static (int Width, int Height, double Hertz) ReadPreferredMode(LiveTarget target)
    {
        var request = new DisplayConfigTargetPreferredMode
        {
            Header = Header(DisplayConfigNative.TypeGetTargetPreferredMode, Marshal.SizeOf<DisplayConfigTargetPreferredMode>(), target.Adapter, target.Key.TargetId),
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

    private static DisplayConfigSourceMode? FindActiveSourceMode(Topology topology, DisplayTargetKey key)
    {
        int index = FindActivePath(topology, key);
        if (index < 0)
        {
            return null;
        }

        uint modeIndex = topology.Paths[index].SourceInfo.ModeInfoIdx;
        return modeIndex < topology.Modes.Length && topology.Modes[modeIndex].InfoType == DisplayConfigNative.ModeInfoTypeSource
            ? topology.Modes[modeIndex].SourceMode
            : null;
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

    private static DisplayConfigRational ToRational(double hertz)
    {
        return new DisplayConfigRational { Numerator = (uint)Math.Round(hertz * 1000, MidpointRounding.AwayFromZero), Denominator = 1000 };
    }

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

    /// <summary>A connected output as the graphics driver describes it; the adapter is only valid until the next reboot.</summary>
    /// <param name="Key">The adapter and target id.</param>
    /// <param name="Adapter">The adapter LUID.</param>
    /// <param name="DevicePath">The monitor device path.</param>
    /// <param name="FriendlyName">The monitor name.</param>
    /// <param name="EdidManufacturerId">The EDID manufacturer id.</param>
    /// <param name="EdidProductCodeId">The EDID product code id.</param>
    /// <param name="HdrSupported">Whether the output can show HDR.</param>
    /// <param name="HdrEnabled">Whether HDR is on.</param>
    internal sealed record LiveTarget(
        DisplayTargetKey Key,
        Luid Adapter,
        string DevicePath,
        string FriendlyName,
        ushort EdidManufacturerId,
        ushort EdidProductCodeId,
        bool HdrSupported,
        bool HdrEnabled);

    /// <summary>The identity of an output while the PC runs: the packed adapter LUID and the target id.</summary>
    /// <param name="Adapter">The packed adapter LUID.</param>
    /// <param name="TargetId">The target id.</param>
    internal readonly record struct DisplayTargetKey(long Adapter, uint TargetId);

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
