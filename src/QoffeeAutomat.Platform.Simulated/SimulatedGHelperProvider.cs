using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Simulated;

/// <summary>
/// An in-memory G-Helper (PLAN.md S11, D-057, T728) so that the profiles, the API and the UI can be developed and tested without an ASUS laptop.
/// It is installed and runs by default. <see cref="ApplyConfigAsync"/> merges like the real one and gives G-Helper a new process id, and
/// <see cref="ApplyLiveAsync"/> changes the simulated firmware without touching the configuration.
/// </summary>
public sealed class SimulatedGHelperProvider : IGHelperProvider
{
    /// <summary>The path of the simulated program.</summary>
    public const string ExePath = @"C:\Tools\GHelper\GHelper.exe";

    /// <summary>The path of the simulated configuration file.</summary>
    public const string ConfigPath = @"C:\Users\simulated\AppData\Roaming\GHelper\config.json";

    private const string DefaultConfig = """
        {
          "performance_mode": 0,
          "performance_0": 2,
          "performance_1": 0,
          "gpu_mode": 1,
          "gpu_auto": 0,
          "charge_limit": 100,
          "screen_auto": 1,
          "min_rate": 60,
          "max_rate": -1,
          "keyboard_brightness": 2,
          "keyboard_brightness_ac": 1,
          "aura_mode": 0,
          "aura_color": -1,
          "aura_speed": 1,
          "fan_profile_cpu_0": "1E-2D-32-3C-46-50-5A-64-05-0A-14-1E-28-37-46-55",
          "ui_mode": "dark"
        }
        """;

    private static readonly GHelperLiveCapability FullLive = new(true, true, null);

    private readonly object _gate = new();
    private IReadOnlyDictionary<string, JsonElement> _config = GHelperConfigFile.Parse(System.Text.Encoding.UTF8.GetBytes(DefaultConfig));
    private GHelperLiveCapability _live = FullLive;
    private bool _installed = true;
    private bool _available = true;
    private bool _manualPath;
    private int _processId = 4711;
    private string? _nextFailure;
    private int _restartCount;
    private int? _livePerformanceMode;
    private int? _liveChargeLimit;

    /// <inheritdoc />
    public bool Supported => true;

    /// <summary>How many times G-Helper was restarted with a changed configuration.</summary>
    public int RestartCount
    {
        get
        {
            lock (_gate)
            {
                return _restartCount;
            }
        }
    }

    /// <summary>What was last set in the simulated firmware.</summary>
    public (int? PerformanceMode, int? ChargeLimitPercent) Firmware
    {
        get
        {
            lock (_gate)
            {
                return (_livePerformanceMode, _liveChargeLimit);
            }
        }
    }

    /// <summary>The members of the simulated configuration file.</summary>
    public IReadOnlyDictionary<string, JsonElement> Config
    {
        get
        {
            lock (_gate)
            {
                return _config;
            }
        }
    }

    /// <summary>Installs or removes G-Helper.</summary>
    /// <param name="installed">Whether it is installed.</param>
    /// <param name="manualPath">Whether a path is set in the agent settings.</param>
    public void SetInstalled(bool installed, bool manualPath = false)
    {
        lock (_gate)
        {
            _installed = installed;
            _manualPath = manualPath;
        }
    }

    /// <summary>Simulates that a user is logged in, or that nobody is.</summary>
    /// <param name="available">Whether a session can be asked.</param>
    public void SetAvailable(bool available)
    {
        lock (_gate)
        {
            _available = available;
        }
    }

    /// <summary>Sets what the simulated firmware offers.</summary>
    /// <param name="live">The capability.</param>
    public void SetLive(GHelperLiveCapability live)
    {
        ArgumentNullException.ThrowIfNull(live);

        lock (_gate)
        {
            _live = live;
        }
    }

    /// <summary>Makes the next restart with a changed configuration fail once.</summary>
    /// <param name="message">The error message.</param>
    public void FailNextApply(string message)
    {
        lock (_gate)
        {
            _nextFailure = message;
        }
    }

    /// <summary>Changes the configuration like a user who works with G-Helper itself.</summary>
    /// <param name="changes">The members to set; the value null removes a member.</param>
    public void ChangeConfig(IReadOnlyDictionary<string, JsonElement> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        lock (_gate)
        {
            _config = GHelperConfigFile.Parse(GHelperConfigFile.Merge(_config, changes));
        }
    }

    /// <inheritdoc />
    public Task<GHelperSnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            bool readable = _installed && _available;
            return Task.FromResult(new GHelperSnapshot(
                _available,
                _installed,
                _manualPath,
                readable ? _processId : null,
                _installed ? (_manualPath ? GHelperSources.Settings : GHelperSources.Process) : null,
                _installed ? ExePath : null,
                _installed ? ConfigPath : null,
                readable ? _config : null,
                _live,
                (_available, _installed) switch
                {
                    (false, _) => "No user is logged in.",
                    (true, false) => "G-Helper was not found.",
                    _ => null,
                }));
        }
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyConfigAsync(IReadOnlyDictionary<string, JsonElement> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_available)
            {
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.NoSession, "No user is logged in."));
            }

            if (!_installed)
            {
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.BadRequest, "G-Helper was not found."));
            }

            if (_nextFailure is { } failure)
            {
                _nextFailure = null;
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.Internal, failure));
            }

            _config = GHelperConfigFile.Parse(GHelperConfigFile.Merge(_config, changes));
            _processId++;
            _restartCount++;
            return Task.FromResult(new ExecutionResult(0, "The configuration was written and G-Helper was restarted.", string.Empty));
        }
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyLiveAsync(int? performanceMode, int? chargeLimitPercent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if ((performanceMode is not null && !_live.PerformanceMode) || (chargeLimitPercent is not null && !_live.ChargeLimit))
            {
                return Task.FromResult(ExecutionResult.Failure(ErrorCodes.BadRequest, _live.Message ?? "The firmware does not offer this setting."));
            }

            _livePerformanceMode = performanceMode ?? _livePerformanceMode;
            _liveChargeLimit = chargeLimitPercent ?? _liveChargeLimit;
            return Task.FromResult(new ExecutionResult(0, "The firmware accepted the settings.", string.Empty));
        }
    }
}
