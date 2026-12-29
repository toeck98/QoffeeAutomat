using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>What the built-in action <c>ghelper.apply_profile</c> needs from <see cref="GHelperProfileEngine"/>.</summary>
public interface IGHelperProfileController
{
    /// <summary>Applies a saved profile.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The execution result.</returns>
    Task<ExecutionResult> ApplyAsync(string profileId, CancellationToken cancellationToken);
}

/// <summary>
/// Manages the G-Helper profiles (<c>config/ghelper/&lt;id&gt;.json</c>, PLAN.md S06, D-058, T728): follows the config store, finds the profile
/// that is in effect and applies a profile, either by restarting G-Helper with a changed configuration or live through the firmware. A live
/// change is not visible in the configuration of G-Helper, so the engine remembers it until G-Helper restarts, somebody changes the same
/// settings there, or the agent restarts.
/// </summary>
public sealed class GHelperProfileEngine : IGHelperProfileController, IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly IConfigStore _config;
    private readonly IGHelperProvider _provider;
    private readonly ConfigSubscription _subscription;
    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<GHelperProfileDocument> _profiles = [];
    private Dictionary<string, GHelperProfileDocument> _byId = new(StringComparer.Ordinal);
    private LiveChange? _live;
    private string? _lastApplied;
    private bool _notifyPending;
    private bool _disposed;
    private Task? _pump;

    /// <summary>Creates the engine.</summary>
    /// <param name="config">The config store.</param>
    /// <param name="provider">Finds and changes G-Helper.</param>
    public GHelperProfileEngine(IConfigStore config, IGHelperProvider provider)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(provider);

        _config = config;
        _provider = provider;
        _subscription = config.Subscribe();
        Refresh(markPending: false);
    }

    /// <summary>Raised after the set of profiles or one of them changed.</summary>
    public event EventHandler? ProfilesChanged;

    /// <summary>Raised after a profile was applied, so the metric <c>ghelper.profile</c> refreshes immediately.</summary>
    public event EventHandler? StateChanged;

    /// <summary>True when the platform can work with G-Helper.</summary>
    public bool Supported => _provider.Supported;

    /// <summary>All G-Helper profiles in the effective configuration, ordered by id.</summary>
    public IReadOnlyList<GHelperProfileDocument> Profiles
    {
        get
        {
            Refresh(markPending: true);
            lock (_gate)
            {
                return _profiles;
            }
        }
    }

    /// <summary>Finds a profile by id.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <returns>The document, or null if there is none.</returns>
    public GHelperProfileDocument? Find(string profileId)
    {
        if (string.IsNullOrEmpty(profileId))
        {
            return null;
        }

        Refresh(markPending: true);
        lock (_gate)
        {
            return _byId.GetValueOrDefault(profileId);
        }
    }

    /// <summary>Reads the state of G-Helper and adds the active profile.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The status.</returns>
    public async Task<GHelperStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        GHelperSnapshot snapshot = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
        return new GHelperStatus(
            _provider.Supported,
            snapshot.Available,
            snapshot.Installed,
            snapshot.ManualPath,
            snapshot.ProcessId is not null,
            snapshot.Config is not null,
            snapshot.Live,
            snapshot.Source,
            snapshot.ExePath,
            snapshot.ConfigPath,
            FindActive(snapshot),
            snapshot.Message);
    }

    /// <summary>Reads the live settings of G-Helper so that a profile can take them over.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The settings, or null with the reason.</returns>
    public async Task<(GHelperConfigSnapshot? Config, string? Problem)> ReadConfigAsync(CancellationToken cancellationToken)
    {
        GHelperSnapshot snapshot = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Config is { } config
            ? (new GHelperConfigSnapshot(GHelperConfigMapper.ReadSettings(config), GHelperConfigMapper.ReadModeExtras(config), config), null)
            : (null, snapshot.Message ?? "The configuration of G-Helper cannot be read.");
    }

    /// <summary>The value of the metric <c>ghelper.profile</c>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The id of the active profile, <see cref="GHelperNames.CustomProfileValue"/> when none matches, or null while the configuration cannot be read.</returns>
    public async Task<string?> GetActiveProfileValueAsync(CancellationToken cancellationToken)
    {
        GHelperSnapshot snapshot = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Config is null ? null : FindActive(snapshot) ?? GHelperNames.CustomProfileValue;
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ApplyAsync(string profileId, CancellationToken cancellationToken)
    {
        GHelperApplyResult result = await ApplyProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        return result.Applied
            ? new ExecutionResult(0, result.Message, string.Empty)
            : ExecutionResult.Failure(result.ErrorCode ?? ErrorCodes.Internal, result.Message);
    }

    /// <summary>Applies a profile in the way that it asks for.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome.</returns>
    public async Task<GHelperApplyResult> ApplyProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profileId);

        GHelperProfileDocument? profile = Find(profileId);
        if (profile is null)
        {
            return Failed($"There is no G-Helper profile '{profileId}'.", ErrorCodes.InvalidVars);
        }

        if (!profile.Enabled)
        {
            return Failed($"The G-Helper profile '{profile.Name}' is disabled.", ErrorCodes.InvalidVars);
        }

        if (!_provider.Supported)
        {
            return Failed("This platform cannot work with G-Helper.", ErrorCodes.BadRequest);
        }

        GHelperApplyResult result;
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            result = await ApplyLockedAsync(profile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operation.Release();
        }

        // Also after a failure: a part of the change can be in effect.
        RaiseStateChanged();
        return result;
    }

    /// <summary>
    /// Reads the profiles that the configuration holds now and starts watching the config store for changes. Calling it twice has no effect.
    /// </summary>
    public void Start()
    {
        // The DI container creates the engine before ConfigLoadService loads config/ghelper/*.json, and the initial load raises no change
        // events: take the loaded profiles now, so that the metric engine started next describes ghelper.profile.
        Refresh(markPending: false);
        lock (_gate)
        {
            _pump ??= Task.Run(() => PumpAsync(_stop.Token));
        }
    }

    /// <summary>Stops watching the config store.</summary>
    public void Dispose()
    {
        Task? pump;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pump = _pump;
        }

        _stop.Cancel();
        _subscription.Dispose();
        try
        {
            pump?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }

        _stop.Dispose();
        _operation.Dispose();
    }

    private static GHelperApplyResult Failed(string message, string errorCode)
    {
        return new GHelperApplyResult(false, message, ErrorCode: errorCode);
    }

    private static string MessageOf(ExecutionResult result)
    {
        return result.StandardError.Length > 0 ? result.StandardError : result.StandardOutput;
    }

    private async Task<GHelperApplyResult> ApplyLockedAsync(GHelperProfileDocument profile, CancellationToken cancellationToken)
    {
        string? liveProblem = null;
        if (string.Equals(profile.ApplyMode, GHelperApplyModes.Live, StringComparison.Ordinal))
        {
            GHelperProfileSettings settings = profile.Settings ?? new GHelperProfileSettings();
            ExecutionResult live = await _provider
                .ApplyLiveAsync(settings.PerformanceMode, settings.ChargeLimitPercent, cancellationToken)
                .ConfigureAwait(false);
            if (live.Succeeded)
            {
                GHelperSnapshot after = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    _live = new LiveChange(profile, after.ProcessId, after.Config is null ? null : GHelperConfigMapper.LiveFingerprint(after.Config));
                    _lastApplied = profile.Id;
                }

                return new GHelperApplyResult(true, $"Applied G-Helper profile '{profile.Name}' without a restart.", GHelperApplyModes.Live);
            }

            liveProblem = MessageOf(live);
            if (!profile.FallbackToRestart)
            {
                return Failed("The profile cannot be applied live: " + liveProblem, live.ErrorCode ?? ErrorCodes.Internal);
            }
        }

        ExecutionResult written = await _provider.ApplyConfigAsync(GHelperConfigMapper.ToChanges(profile), cancellationToken).ConfigureAwait(false);
        if (!written.Succeeded)
        {
            string reason = MessageOf(written);
            return Failed(
                liveProblem is null ? reason : $"The profile cannot be applied live ({liveProblem}), and the restart failed: {reason}",
                written.ErrorCode ?? ErrorCodes.Internal);
        }

        lock (_gate)
        {
            _live = null;
            _lastApplied = profile.Id;
        }

        string message = $"Applied G-Helper profile '{profile.Name}'. {MessageOf(written)}".TrimEnd();
        return new GHelperApplyResult(
            true,
            liveProblem is null ? message : $"{message} It could not be applied live: {liveProblem}",
            GHelperApplyModes.Restart,
            FellBack: liveProblem is not null);
    }

    /// <summary>
    /// The profile that is in effect. Several can match, because a profile only names some settings: the one that was applied last wins, then
    /// the one that sets the most, then the first by id.
    /// </summary>
    private string? FindActive(GHelperSnapshot snapshot)
    {
        if (snapshot.Config is not { } config)
        {
            return null;
        }

        IReadOnlyList<GHelperProfileDocument> profiles = Profiles;
        LiveChange? live;
        string? last;
        lock (_gate)
        {
            live = _live;
            last = _lastApplied;
        }

        if (live is not null)
        {
            bool current = live.ProcessId == snapshot.ProcessId
                && live.Fingerprint == GHelperConfigMapper.LiveFingerprint(config)
                && profiles.Any(profile => profile.Enabled
                    && string.Equals(profile.Id, live.Profile.Id, StringComparison.Ordinal)
                    && profile.Settings == live.Profile.Settings);
            if (current)
            {
                return live.Profile.Id;
            }

            // Not in effect any more, for good: G-Helper set the hardware from its own configuration again.
            lock (_gate)
            {
                if (ReferenceEquals(_live, live))
                {
                    _live = null;
                }
            }
        }

        return profiles
            .Where(profile => profile.Enabled && GHelperConfigMapper.Matches(profile, config))
            .OrderByDescending(profile => string.Equals(profile.Id, last, StringComparison.Ordinal))
            .ThenByDescending(profile => GHelperConfigMapper.ToChanges(profile).Count)
            .ThenBy(profile => profile.Id, StringComparer.Ordinal)
            .FirstOrDefault()?.Id;
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ConfigChange change in _subscription.Changes.ReadAllAsync(cancellationToken))
            {
                if (change.Kind != ConfigKind.GHelper)
                {
                    continue;
                }

                Refresh(markPending: true);
                bool raise;
                lock (_gate)
                {
                    raise = _notifyPending;
                    _notifyPending = false;
                }

                if (raise)
                {
                    Raise(ProfilesChanged);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose stopped the pump.
        }
    }

    private void Refresh(bool markPending)
    {
        IReadOnlyList<GHelperProfileDocument> current = _config.Effective.List<GHelperProfileDocument>();
        lock (_gate)
        {
            if (_profiles.SequenceEqual(current))
            {
                return;
            }

            _profiles = current;
            _byId = current.ToDictionary(profile => profile.Id, StringComparer.Ordinal);
            _notifyPending |= markPending;
        }
    }

    private void RaiseStateChanged()
    {
        Raise(StateChanged);
    }

    private void Raise(EventHandler? handlers)
    {
#pragma warning disable CA1031 // A faulty subscriber must neither stop the pump nor fail the result.
        try
        {
            handlers?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // Handlers must not throw.
        }
#pragma warning restore CA1031
    }

    private sealed record LiveChange(GHelperProfileDocument Profile, int? ProcessId, (int? PerformanceMode, int? ChargeLimit)? Fingerprint);
}
