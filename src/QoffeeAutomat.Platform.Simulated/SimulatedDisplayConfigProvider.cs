using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Displays;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Simulated;

/// <summary>
/// An in-memory desktop with three monitors (PLAN.md S11, D-054, T727) so that the display profiles, the API and the UI can be developed
/// and tested without Windows: a primary 2560x1440 at 144 Hz with HDR on, a secondary 1920x1080 at 60 Hz, and a 3840x2160 TV at 60 Hz that
/// is switched off and can show HDR. <see cref="ApplyAsync"/> replaces the desktop by the given monitors like the CCD API does: a monitor
/// that the topology does not mention is switched off.
/// </summary>
public sealed class SimulatedDisplayConfigProvider : IDisplayConfigProvider
{
    /// <summary>The device path of the primary monitor.</summary>
    public const string PrimaryPath = @"\\?\DISPLAY#SIM0001#4&0&UID256#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>The device path of the secondary monitor.</summary>
    public const string SecondaryPath = @"\\?\DISPLAY#SIM0002#4&0&UID257#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>The device path of the TV.</summary>
    public const string TvPath = @"\\?\DISPLAY#SIM0003#4&0&UID258#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    private static readonly int[] DpiScales = [100, 125, 150, 175, 200];

    private readonly object _gate = new();
    private List<DisplayMonitorLive> _monitors;
    private bool _supported = true;
    private string? _nextFailure;
    private int _applyCount;
    private IReadOnlyList<DisplayMonitorConfig>? _lastApplied;

    /// <summary>Creates the provider with the default desktop.</summary>
    public SimulatedDisplayConfigProvider()
    {
        _monitors = DefaultDesktop();
    }

    /// <inheritdoc />
    public bool Supported
    {
        get
        {
            lock (_gate)
            {
                return _supported;
            }
        }
    }

    /// <summary>How many times a topology was applied (not counting validations).</summary>
    public int ApplyCount
    {
        get
        {
            lock (_gate)
            {
                return _applyCount;
            }
        }
    }

    /// <summary>The monitors of the last successful apply; null before the first one.</summary>
    public IReadOnlyList<DisplayMonitorConfig>? LastApplied
    {
        get
        {
            lock (_gate)
            {
                return _lastApplied;
            }
        }
    }

    /// <summary>The monitors that the default desktop has, in the order of the driver.</summary>
    /// <returns>A new list.</returns>
    public static List<DisplayMonitorLive> DefaultDesktop()
    {
        return
        [
            new DisplayMonitorLive(
                PrimaryPath,
                "Simulated Primary 27\"",
                TargetId: 256,
                EdidManufacturerId: 0x1001,
                EdidProductCodeId: 0x0001,
                Enabled: true,
                Primary: true,
                X: 0,
                Y: 0,
                Width: 2560,
                Height: 1440,
                RefreshRateHz: 144,
                Rotation: 0,
                DpiScalePercent: 100,
                HdrEnabled: true,
                CloneGroup: null,
                SupportedDpiScales: DpiScales,
                HdrSupported: true),
            new DisplayMonitorLive(
                SecondaryPath,
                "Simulated Secondary 24\"",
                TargetId: 257,
                EdidManufacturerId: 0x1002,
                EdidProductCodeId: 0x0002,
                Enabled: true,
                Primary: false,
                X: 2560,
                Y: 0,
                Width: 1920,
                Height: 1080,
                RefreshRateHz: 60,
                Rotation: 0,
                DpiScalePercent: 100,
                HdrEnabled: false,
                CloneGroup: null,
                SupportedDpiScales: DpiScales,
                HdrSupported: false),
            new DisplayMonitorLive(
                TvPath,
                "Simulated TV 55\"",
                TargetId: 258,
                EdidManufacturerId: 0x1003,
                EdidProductCodeId: 0x0003,
                Enabled: false,
                Primary: false,
                X: 4480,
                Y: 0,
                Width: 3840,
                Height: 2160,
                RefreshRateHz: 60,
                Rotation: 0,
                DpiScalePercent: 150,
                HdrEnabled: false,
                CloneGroup: null,
                SupportedDpiScales: DpiScales,
                HdrSupported: true),
        ];
    }

    /// <summary>Makes the provider report that it cannot read or change displays, or lets it work again.</summary>
    /// <param name="supported">The new value of <see cref="Supported"/>.</param>
    public void SetSupported(bool supported)
    {
        lock (_gate)
        {
            _supported = supported;
        }
    }

    /// <summary>Makes the next <see cref="ApplyAsync"/> that is not a validation fail once.</summary>
    /// <param name="message">The error message.</param>
    public void FailNextApply(string message)
    {
        lock (_gate)
        {
            _nextFailure = message;
        }
    }

    /// <summary>Replaces the desktop, for example to test a topology that matches no profile.</summary>
    /// <param name="monitors">The new monitors.</param>
    public void SetDesktop(IEnumerable<DisplayMonitorLive> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        lock (_gate)
        {
            _monitors = [.. monitors];
        }
    }

    /// <inheritdoc />
    public Task<DisplayTopologySnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(new DisplayTopologySnapshot([.. _monitors], null, false, null, _supported));
        }
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyAsync(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_supported)
            {
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.NoSession, "The simulated display configuration is not available."));
            }

            string? problem = Check(monitors);
            if (problem is not null)
            {
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.InvalidVars, problem));
            }

            if (validateOnly)
            {
                return Task.FromResult(new ExecutionResult(0, "The display configuration is valid.", string.Empty));
            }

            if (_nextFailure is { } failure)
            {
                _nextFailure = null;
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.Internal, failure));
            }

            var next = new List<DisplayMonitorLive>(_monitors.Count);
            foreach (DisplayMonitorLive current in _monitors)
            {
                DisplayMonitorConfig? wanted = Find(monitors, current);
                next.Add(wanted is null ? current with { Enabled = false, Primary = false } : Merge(current, wanted));
            }

            _monitors = next;
            _applyCount++;
            _lastApplied = [.. monitors];
            return Task.FromResult(new ExecutionResult(0, "The display configuration was applied.", string.Empty));
        }
    }

    private static DisplayMonitorLive Merge(DisplayMonitorLive current, DisplayMonitorConfig wanted)
    {
        if (!wanted.Enabled)
        {
            return current with { Enabled = false, Primary = false };
        }

        return current with
        {
            Enabled = true,
            Primary = wanted.Primary,
            X = wanted.X,
            Y = wanted.Y,
            Width = wanted.Width,
            Height = wanted.Height,
            RefreshRateHz = wanted.RefreshRateHz,
            Rotation = wanted.Rotation,
            DpiScalePercent = wanted.DpiScalePercent ?? current.DpiScalePercent,
            HdrEnabled = current.HdrSupported ? wanted.HdrEnabled ?? current.HdrEnabled : current.HdrEnabled,
            CloneGroup = wanted.CloneGroup,
        };
    }

    private static DisplayMonitorConfig? Find(IReadOnlyList<DisplayMonitorConfig> monitors, DisplayMonitorLive current)
    {
        return monitors.FirstOrDefault(monitor => string.Equals(monitor.DevicePath, current.DevicePath, StringComparison.OrdinalIgnoreCase))
            ?? monitors.FirstOrDefault(monitor => monitor.EdidManufacturerId == current.EdidManufacturerId
                && monitor.EdidProductCodeId == current.EdidProductCodeId
                && monitor.TargetId == current.TargetId);
    }

    private string? Check(IReadOnlyList<DisplayMonitorConfig> monitors)
    {
        if (monitors.Count == 0 || !monitors.Any(monitor => monitor.Enabled))
        {
            return "At least one monitor must stay enabled.";
        }

        foreach (DisplayMonitorConfig monitor in monitors)
        {
            if (_monitors.All(current => Find([monitor], current) is null))
            {
                return $"The monitor '{monitor.FriendlyName}' is not connected.";
            }

            if (monitor.Enabled && (monitor.Width <= 0 || monitor.Height <= 0 || monitor.RefreshRateHz <= 0))
            {
                return $"The monitor '{monitor.FriendlyName}' has no valid mode.";
            }
        }

        return null;
    }
}
