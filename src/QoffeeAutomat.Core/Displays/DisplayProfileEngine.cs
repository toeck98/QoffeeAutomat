using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Displays;

/// <summary>What <see cref="DisplayProfileEngine"/> needs to be driven by the built-in action <c>display.apply_profile</c>.</summary>
public interface IDisplayProfileController
{
    /// <summary>Applies a saved profile for good.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The execution result.</returns>
    Task<ExecutionResult> ApplyAsync(string profileId, CancellationToken cancellationToken);
}

/// <summary>
/// Manages the display profiles (<c>config/displays/&lt;id&gt;.json</c>, PLAN.md S06, D-054, T727): follows the config store, finds the
/// profile that matches the live topology, applies a profile and keeps the safety net of a timed confirmation. A change that is applied
/// with a confirmation time is reverted to the topology of before unless <see cref="ConfirmPendingAsync"/> is called in time, so a
/// profile that leaves the user with a black screen heals itself.
/// </summary>
public sealed class DisplayProfileEngine : IDisplayProfileController, IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly IConfigStore _config;
    private readonly IDisplayConfigProvider _provider;
    private readonly TimeProvider _time;
    private readonly ConfigSubscription _subscription;
    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<DisplayProfileDocument> _profiles = [];
    private Dictionary<string, DisplayProfileDocument> _byId = new(StringComparer.Ordinal);
    private PendingChange? _pending;
    private bool _notifyPending;
    private bool _disposed;
    private Task? _pump;

    /// <summary>Creates the engine.</summary>
    /// <param name="config">The config store.</param>
    /// <param name="provider">Reads and changes the display configuration.</param>
    /// <param name="time">The clock of the confirmation timer; null uses the system clock.</param>
    public DisplayProfileEngine(IConfigStore config, IDisplayConfigProvider provider, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(provider);

        _config = config;
        _provider = provider;
        _time = time ?? TimeProvider.System;
        _subscription = config.Subscribe();
        Refresh(markPending: false);
    }

    /// <summary>Raised after the set of profiles or one of them changed.</summary>
    public event EventHandler? ProfilesChanged;

    /// <summary>Raised after a change was applied, confirmed or reverted so the metric <c>display.profile</c> refreshes immediately.</summary>
    public event EventHandler? StateChanged;

    /// <summary>True when the platform can read and change the display configuration.</summary>
    public bool Supported => _provider.Supported;

    /// <summary>All display profiles in the effective configuration, ordered by id.</summary>
    public IReadOnlyList<DisplayProfileDocument> Profiles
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

    /// <summary>True while an applied change waits for confirmation.</summary>
    public bool PendingConfirmation
    {
        get
        {
            lock (_gate)
            {
                return _pending is not null;
            }
        }
    }

    /// <summary>The whole seconds until the pending change is reverted; null when nothing is pending.</summary>
    public int? RevertInSeconds
    {
        get
        {
            lock (_gate)
            {
                return _pending is null ? null : RemainingSeconds(_pending);
            }
        }
    }

    /// <summary>Finds a profile by id.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <returns>The document, or null if there is none.</returns>
    public DisplayProfileDocument? Find(string profileId)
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

    /// <summary>
    /// Finds the enabled profile that matches a topology. A monitor is matched by its device path, then by EDID ids with the target id,
    /// then by its friendly name. A profile matches when every enabled monitor of the topology is enabled in the profile and every
    /// monitor of the profile has the same enabled state, primary flag and, when enabled, position, size and rotation.
    /// </summary>
    /// <param name="live">The live monitors.</param>
    /// <param name="profiles">The profiles to choose from; disabled ones are ignored.</param>
    /// <returns>The id of the first matching profile in the order given; null for a custom topology.</returns>
    public static string? FindActiveProfile(IReadOnlyList<DisplayMonitorLive> live, IReadOnlyList<DisplayProfileDocument> profiles)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(profiles);

        foreach (DisplayProfileDocument profile in profiles)
        {
            if (profile.Enabled && Matches(live, profile))
            {
                return profile.Id;
            }
        }

        return null;
    }

    /// <summary>Reads the live topology and adds the matching profile and the state of the safety net.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The snapshot.</returns>
    public async Task<DisplayTopologySnapshot> GetCurrentAsync(CancellationToken cancellationToken)
    {
        DisplayTopologySnapshot live = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
        return live with
        {
            ActiveProfileId = live.Supported ? FindActiveProfile(live.Monitors, Profiles) : null,
            PendingConfirmation = PendingConfirmation,
            RevertInSeconds = RevertInSeconds,
        };
    }

    /// <summary>The value of the metric <c>display.profile</c>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The id of the active profile, <see cref="DisplayNames.CustomProfileValue"/> for a topology that matches none, or null while the topology cannot be read.</returns>
    public async Task<string?> GetActiveProfileValueAsync(CancellationToken cancellationToken)
    {
        DisplayTopologySnapshot live = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
        if (!live.Supported)
        {
            return null;
        }

        return FindActiveProfile(live.Monitors, Profiles) ?? DisplayNames.CustomProfileValue;
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ApplyAsync(string profileId, CancellationToken cancellationToken)
    {
        DisplayApplyResult result = await ApplyProfileAsync(profileId, confirmSeconds: null, cancellationToken).ConfigureAwait(false);
        return result.Applied
            ? new ExecutionResult(0, result.Message, string.Empty)
            : ExecutionResult.Failure(result.ErrorCode ?? ErrorCodes.Internal, result.Message);
    }

    /// <summary>Applies a profile.</summary>
    /// <param name="profileId">The profile id.</param>
    /// <param name="confirmSeconds">
    /// When greater than zero (clamped to <see cref="DisplayNames.MinConfirmSeconds"/>..<see cref="DisplayNames.MaxConfirmSeconds"/>), the
    /// topology of before is remembered and restored unless <see cref="ConfirmPendingAsync"/> is called within that time. Null or zero
    /// applies the profile for good (and confirms a change that was still pending).
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome.</returns>
    public async Task<DisplayApplyResult> ApplyProfileAsync(string profileId, int? confirmSeconds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profileId);

        DisplayProfileDocument? profile = Find(profileId);
        if (profile is null)
        {
            return Failed($"There is no display profile '{profileId}'.", ErrorCodes.InvalidVars);
        }

        if (!profile.Enabled)
        {
            return Failed($"The display profile '{profile.Name}' is disabled.", ErrorCodes.InvalidVars);
        }

        if (!_provider.Supported)
        {
            return Failed("This platform cannot change the display configuration.", ErrorCodes.BadRequest);
        }

        int? confirm = confirmSeconds is > 0
            ? Math.Clamp(confirmSeconds.Value, DisplayNames.MinConfirmSeconds, DisplayNames.MaxConfirmSeconds)
            : null;

        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A change that is already pending keeps the topology it would revert to: reverting must reach the state before the first change.
            IReadOnlyList<DisplayMonitorConfig>? snapshot = PeekPendingSnapshot();
            if (snapshot is null && confirm is not null)
            {
                DisplayTopologySnapshot before = await _provider.QueryAsync(cancellationToken).ConfigureAwait(false);
                if (!before.Supported || before.Monitors.Count == 0)
                {
                    return Failed("The current display configuration cannot be read, so the change cannot be reverted.", ErrorCodes.NoSession);
                }

                snapshot = [.. before.Monitors.Select(monitor => monitor.ToConfig())];
            }

            ExecutionResult applied = await _provider.ApplyAsync(profile.Monitors, validateOnly: false, cancellationToken).ConfigureAwait(false);
            if (!applied.Succeeded)
            {
                return Failed(MessageOf(applied), applied.ErrorCode ?? ErrorCodes.Internal);
            }

            if (confirm is { } seconds && snapshot is not null)
            {
                StartPending(snapshot, seconds);
            }
            else
            {
                // Applied for good: a change that was still pending is confirmed by it.
                TakePendingSnapshot();
            }
        }
        finally
        {
            _operation.Release();
        }

        RaiseStateChanged();
        int? remaining = RevertInSeconds;
        return new DisplayApplyResult(
            true,
            $"Applied display profile '{profile.Name}'.",
            remaining is not null,
            remaining);
    }

    /// <summary>Keeps the pending change: the timer is stopped and the topology of before is forgotten.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome; not applied when nothing was pending.</returns>
    public async Task<DisplayApplyResult> ConfirmPendingAsync(CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TakePendingSnapshot() is null)
            {
                return new DisplayApplyResult(false, "No display change is waiting for confirmation.", false, null);
            }
        }
        finally
        {
            _operation.Release();
        }

        RaiseStateChanged();
        return new DisplayApplyResult(true, "The display change was confirmed.", false, null);
    }

    /// <summary>Restores the topology of before the pending change immediately.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome; not applied when nothing was pending or the topology could not be restored.</returns>
    public async Task<DisplayApplyResult> RevertPendingAsync(CancellationToken cancellationToken)
    {
        DisplayApplyResult result;
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<DisplayMonitorConfig>? snapshot = TakePendingSnapshot();
            if (snapshot is null)
            {
                return new DisplayApplyResult(false, "No display change is waiting for confirmation.", false, null);
            }

            ExecutionResult restored = await _provider.ApplyAsync(snapshot, validateOnly: false, cancellationToken).ConfigureAwait(false);
            result = restored.Succeeded
                ? new DisplayApplyResult(true, "The display change was reverted.", false, null)
                : Failed("The display change could not be reverted: " + MessageOf(restored), restored.ErrorCode ?? ErrorCodes.Internal);
        }
        finally
        {
            _operation.Release();
        }

        RaiseStateChanged();
        return result;
    }

    /// <summary>
    /// Reads the display profiles that the configuration holds now and starts watching the config store for display profile changes.
    /// Calling it twice has no effect.
    /// </summary>
    public void Start()
    {
        // The DI container creates the engine before ConfigLoadService loads config/displays/*.json, and the initial load raises no
        // change events: take the loaded profiles now, so that the metric engine started next describes display.profile.
        Refresh(markPending: false);
        lock (_gate)
        {
            _pump ??= Task.Run(() => PumpAsync(_stop.Token));
        }
    }

    /// <summary>Stops watching the config store and drops a pending confirmation without reverting it.</summary>
    public void Dispose()
    {
        Task? pump;
        PendingChange? pending;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pump = _pump;
            pending = _pending;
            _pending = null;
        }

        pending?.Timer.Dispose();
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

    private static DisplayApplyResult Failed(string message, string errorCode)
    {
        return new DisplayApplyResult(false, message, false, null, errorCode);
    }

    private static string MessageOf(ExecutionResult result)
    {
        string text = result.StandardError.Length > 0 ? result.StandardError : result.StandardOutput;
        return text.Length > 0 ? text : "The display configuration was not accepted.";
    }

    private static bool Matches(IReadOnlyList<DisplayMonitorLive> live, DisplayProfileDocument profile)
    {
        var used = new HashSet<DisplayMonitorLive>(ReferenceEqualityComparer.Instance);
        foreach (DisplayMonitorConfig wanted in profile.Monitors)
        {
            DisplayMonitorLive? actual = FindMonitor(live, wanted, used);
            if (actual is null)
            {
                // The monitor is not connected: only fine when the profile wants it off.
                if (wanted.Enabled)
                {
                    return false;
                }

                continue;
            }

            used.Add(actual);
            if (actual.Enabled != wanted.Enabled)
            {
                return false;
            }

            if (wanted.Enabled
                && (actual.Primary != wanted.Primary
                    || actual.X != wanted.X
                    || actual.Y != wanted.Y
                    || !DisplayGeometry.DimensionsMatch(actual.Width, actual.Height, wanted.Width, wanted.Height, wanted.Rotation)
                    || actual.Rotation != wanted.Rotation))
            {
                return false;
            }
        }

        // A monitor that is on but that the profile does not mention is a different topology.
        return live.All(monitor => !monitor.Enabled || used.Contains(monitor));
    }

    private static DisplayMonitorLive? FindMonitor(IReadOnlyList<DisplayMonitorLive> live, DisplayMonitorConfig wanted, HashSet<DisplayMonitorLive> used)
    {
        DisplayMonitorLive? byPath = live.FirstOrDefault(monitor => !used.Contains(monitor)
            && string.Equals(monitor.DevicePath, wanted.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (byPath is not null)
        {
            return byPath;
        }

        DisplayMonitorLive? byEdid = live.FirstOrDefault(monitor => !used.Contains(monitor)
            && monitor.EdidManufacturerId == wanted.EdidManufacturerId
            && monitor.EdidProductCodeId == wanted.EdidProductCodeId
            && monitor.TargetId == wanted.TargetId);
        if (byEdid is not null)
        {
            return byEdid;
        }

        return live.FirstOrDefault(monitor => !used.Contains(monitor)
            && wanted.FriendlyName.Length > 0
            && string.Equals(monitor.FriendlyName, wanted.FriendlyName, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<DisplayMonitorConfig>? PeekPendingSnapshot()
    {
        lock (_gate)
        {
            return _pending?.Snapshot;
        }
    }

    /// <summary>Stops the timer of a pending change and returns the topology it would have reverted to; null when nothing was pending.</summary>
    private IReadOnlyList<DisplayMonitorConfig>? TakePendingSnapshot()
    {
        PendingChange? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }

        pending?.Timer.Dispose();
        return pending?.Snapshot;
    }

    private void StartPending(IReadOnlyList<DisplayMonitorConfig> snapshot, int seconds)
    {
        var due = TimeSpan.FromSeconds(seconds);
        PendingChange? created = null;
        ITimer timer = _time.CreateTimer(_ => OnConfirmationExpired(created!), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        created = new PendingChange(snapshot, _time.GetUtcNow() + due, timer);
        PendingChange? replaced;
        lock (_gate)
        {
            if (_disposed)
            {
                timer.Dispose();
                return;
            }

            replaced = _pending;
            _pending = created;
        }

        replaced?.Timer.Dispose();
        timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private void OnConfirmationExpired(PendingChange expired)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_pending, expired))
            {
                return;
            }
        }

        _ = Task.Run(() => RevertExpiredAsync(expired), CancellationToken.None);
    }

    private async Task RevertExpiredAsync(PendingChange expired)
    {
#pragma warning disable CA1031 // The timer has nobody to report to; the display stays as it is and the next request shows the state.
        try
        {
            await _operation.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_pending, expired))
                    {
                        return;
                    }

                    _pending = null;
                }

                expired.Timer.Dispose();
                await _provider.ApplyAsync(expired.Snapshot, validateOnly: false, _stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _operation.Release();
            }

            RaiseStateChanged();
        }
        catch (Exception)
        {
            // Disposed or cancelled while reverting.
        }
#pragma warning restore CA1031
    }

    private int RemainingSeconds(PendingChange pending)
    {
        double remaining = (pending.Deadline - _time.GetUtcNow()).TotalSeconds;
        return (int)Math.Max(0, Math.Ceiling(remaining));
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ConfigChange change in _subscription.Changes.ReadAllAsync(cancellationToken))
            {
                if (change.Kind != ConfigKind.Display)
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
                    RaiseProfilesChanged();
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
        IReadOnlyList<DisplayProfileDocument> current = _config.Effective.List<DisplayProfileDocument>();
        lock (_gate)
        {
            if (SameDocuments(_profiles, current))
            {
                return;
            }

            _profiles = current;
            _byId = current.ToDictionary(profile => profile.Id, StringComparer.Ordinal);
            _notifyPending |= markPending;
        }
    }

    private void RaiseProfilesChanged()
    {
#pragma warning disable CA1031 // A faulty subscriber must not stop the pump.
        try
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // Handlers must not throw.
        }
#pragma warning restore CA1031
    }

    private void RaiseStateChanged()
    {
#pragma warning disable CA1031 // A faulty subscriber must not fail the result.
        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // Handlers must not throw.
        }
#pragma warning restore CA1031
    }

    private static bool SameDocuments(IReadOnlyList<DisplayProfileDocument> left, IReadOnlyList<DisplayProfileDocument> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!ReferenceEquals(left[index], right[index]) && !left[index].Equals(right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record PendingChange(IReadOnlyList<DisplayMonitorConfig> Snapshot, DateTimeOffset Deadline, ITimer Timer);
}
