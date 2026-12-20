using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.Metrics.Custom;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Apps;

/// <summary>Arguments of <see cref="AppEngine.StateChanged"/>.</summary>
public sealed class AppStateChangedEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="appId">The app whose running state should be refreshed.</param>
    public AppStateChangedEventArgs(string appId)
    {
        AppId = appId;
    }

    /// <summary>The app id.</summary>
    public string AppId { get; }

    /// <summary>The id of the running state metric of the app.</summary>
    public string MetricId => AppNames.MetricId(AppId);
}

/// <summary>What <see cref="CommandEngine"/> needs from <see cref="AppEngine"/> to run a generated <c>app_&lt;id&gt;</c> command.</summary>
public interface IAppController
{
    /// <summary>Starts or stops the managed application idempotently.</summary>
    /// <param name="appId">The app id.</param>
    /// <param name="running">True to launch the app, false to stop it.</param>
    /// <param name="context">The execution context of the generated command run.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The execution result.</returns>
    Task<ExecutionResult> SetRunningAsync(string appId, bool running, ActionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Manages configured applications (<c>config/apps/&lt;id&gt;.json</c>, PLAN.md S06, D-052, T721): tracks the effective
/// list of apps, probes live running state through <see cref="IProcessNameSource"/>, and handles idempotent start/stop
/// transitions invoked by the generated <c>app_&lt;id&gt;</c> commands or the management API.
/// </summary>
public sealed class AppEngine : IAppController, IDisposable
{
    private readonly object _gate = new();
    private readonly IConfigStore _config;
    private readonly IProcessNameSource _processes;
    private readonly IBuiltinActionProvider _builtins;
    private readonly ConfigSubscription _subscription;
    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<AppDocument> _apps = [];
    private Dictionary<string, AppDocument> _byId = new(StringComparer.Ordinal);
    private bool _notifyPending;
    private bool _disposed;
    private Task? _pump;

    /// <summary>Creates the engine.</summary>
    /// <param name="config">The config store.</param>
    /// <param name="processes">Probes running process names.</param>
    /// <param name="builtins">Executes <c>process.stop</c> when stopping an app.</param>
    public AppEngine(IConfigStore config, IProcessNameSource processes, IBuiltinActionProvider builtins)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(builtins);

        _config = config;
        _processes = processes;
        _builtins = builtins;
        _subscription = config.Subscribe();
        Refresh(markPending: false);
    }

    /// <summary>Raised after the set of apps or one of them changed.</summary>
    public event EventHandler? AppsChanged;

    /// <summary>Raised right after an app start or stop action finishes so the running metric refreshes immediately.</summary>
    public event EventHandler<AppStateChangedEventArgs>? StateChanged;

    /// <summary>All managed applications in the effective configuration, ordered by id.</summary>
    public IReadOnlyList<AppDocument> Apps
    {
        get
        {
            Refresh(markPending: true);
            lock (_gate)
            {
                return _apps;
            }
        }
    }

    /// <summary>Finds an app by id.</summary>
    /// <param name="appId">The app id.</param>
    /// <returns>The app document, or null if not found.</returns>
    public AppDocument? Find(string appId)
    {
        if (string.IsNullOrEmpty(appId))
        {
            return null;
        }

        Refresh(markPending: true);
        lock (_gate)
        {
            return _byId.GetValueOrDefault(appId);
        }
    }

    /// <summary>Checks whether the given app is currently running.</summary>
    /// <param name="app">The app document.</param>
    /// <returns>True when a matching process is running.</returns>
    public bool IsRunning(AppDocument app)
    {
        ArgumentNullException.ThrowIfNull(app);

        string effectiveName = app.GetEffectiveProcessName();
        if (effectiveName.Length == 0)
        {
            return false;
        }

        IReadOnlySet<string> running = _processes.GetRunningProcessNames();
        return ProcessNames.IsRunning(running, effectiveName);
    }

    /// <summary>Builds the live state snapshot for an app using an optional pre-fetched process set.</summary>
    /// <param name="app">The app document.</param>
    /// <param name="runningProcesses">Pre-fetched process names; null reads once from <see cref="IProcessNameSource"/>.</param>
    /// <returns>The state snapshot.</returns>
    public AppState GetState(AppDocument app, IReadOnlySet<string>? runningProcesses = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        string effectiveName = app.GetEffectiveProcessName();
        bool running = effectiveName.Length > 0
            && ProcessNames.IsRunning(runningProcesses ?? _processes.GetRunningProcessNames(), effectiveName);
        return new AppState(app.Id, running, effectiveName);
    }

    /// <summary>Builds live state items for all effective apps with a single process-table scan.</summary>
    /// <returns>All apps paired with their live state, ordered by id.</returns>
    public IReadOnlyList<AppItem> ListItems()
    {
        IReadOnlyList<AppDocument> apps = Apps;
        IReadOnlySet<string> running = apps.Count == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : _processes.GetRunningProcessNames();
        return [.. apps.Select(app => new AppItem(app, GetState(app, running)))];
    }

    /// <summary>Lists the currently running process names for the running-process picker (T723).</summary>
    /// <returns>Distinct normalized names (no directory, no <c>.exe</c>), sorted ignoring case.</returns>
    public IReadOnlyList<string> ListRunningProcessNames()
    {
        return
        [
            .. _processes.GetRunningProcessNames()
                .Select(AppNames.NormalizeProcessName)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> SetRunningAsync(string appId, bool running, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(appId);
        ArgumentNullException.ThrowIfNull(context);

        AppDocument? app = Find(appId);
        if (app is null)
        {
            return ExecutionResult.Failure(ErrorCodes.UnknownCommand, $"There is no managed application '{appId}'.");
        }

        try
        {
            return running
                ? await StartAppAsync(app, context, cancellationToken).ConfigureAwait(false)
                : await StopAppAsync(app, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RaiseStateChanged(app.Id);
        }
    }

    /// <summary>
    /// Reads the apps that the configuration holds now and starts watching the config store for app changes. Calling it twice has
    /// no effect.
    /// </summary>
    public void Start()
    {
        // The DI container creates the engine before ConfigLoadService loads config/apps/*.json, and the initial load raises no
        // change events: take the loaded apps now, so that the metric engine started next describes app.<id>.running.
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
    }

    private async Task<ExecutionResult> StartAppAsync(AppDocument app, ActionContext context, CancellationToken cancellationToken)
    {
        if (IsRunning(app))
        {
            return new ExecutionResult(0, $"Application '{app.Name}' is already running.", string.Empty);
        }

        var request = new ProcessLaunchRequest(
            AppNames.NormalizeExecutablePath(app.Executable),
            app.Args ?? [],
            string.IsNullOrWhiteSpace(app.WorkingDirectory) ? null : app.WorkingDirectory,
            context.Environment,
            context.Timeout,
            WaitForExit: false,
            CaptureOutput: false);
        return await context.Launcher.LaunchAsync(app.RunAs, request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ExecutionResult> StopAppAsync(AppDocument app, CancellationToken cancellationToken)
    {
        if (!IsRunning(app))
        {
            return new ExecutionResult(0, $"Application '{app.Name}' is already stopped.", string.Empty);
        }

        string effectiveName = app.GetEffectiveProcessName();
        if (effectiveName.Length == 0)
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, $"Application '{app.Name}' has no executable or process name to stop.");
        }

        var variables = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [ProcessStopSpec.ProcessName] = effectiveName,
            [ProcessStopSpec.StopMode] = app.StopMode,
            [ProcessStopSpec.TimeoutSeconds] = (long)Math.Clamp(app.StopTimeoutSeconds, AppNames.MinStopTimeoutSeconds, AppNames.MaxStopTimeoutSeconds),
        };
        return await _builtins.ExecuteAsync(ProcessStopSpec.ActionName, variables, cancellationToken).ConfigureAwait(false);
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ConfigChange change in _subscription.Changes.ReadAllAsync(cancellationToken))
            {
                if (change.Kind != ConfigKind.App)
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
                    RaiseAppsChanged();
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
        IReadOnlyList<AppDocument> current = _config.Effective.List<AppDocument>();
        lock (_gate)
        {
            if (SameDocuments(_apps, current))
            {
                return;
            }

            _apps = current;
            _byId = current.ToDictionary(app => app.Id, StringComparer.Ordinal);
            _notifyPending |= markPending;
        }
    }

    private void RaiseAppsChanged()
    {
#pragma warning disable CA1031 // A faulty subscriber must not stop the pump.
        try
        {
            AppsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // Handlers must not throw.
        }
#pragma warning restore CA1031
    }

    private void RaiseStateChanged(string appId)
    {
#pragma warning disable CA1031 // A faulty subscriber must not fail the start/stop result.
        try
        {
            StateChanged?.Invoke(this, new AppStateChangedEventArgs(appId));
        }
        catch (Exception)
        {
            // Handlers must not throw.
        }
#pragma warning restore CA1031
    }

    private static bool SameDocuments(IReadOnlyList<AppDocument> left, IReadOnlyList<AppDocument> right)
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
}
