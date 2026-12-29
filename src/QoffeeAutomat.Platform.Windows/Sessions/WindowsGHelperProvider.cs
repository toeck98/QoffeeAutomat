using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Windows.Sessions;

/// <summary>
/// The <see cref="IGHelperProvider"/> of the Windows agent (PLAN.md S11, D-057, T728). G-Helper, its startup task and its configuration belong to
/// the logged-in user, so the SessionHost of the active session works with them (<c>query_ghelper_request</c>, <c>apply_ghelper_request</c>). The
/// service does the two things that need more rights: it ends a G-Helper that runs elevated and calls the ASUS firmware.
/// </summary>
public sealed class WindowsGHelperProvider : IGHelperProvider
{
    /// <summary>The default time that finding G-Helper may take.</summary>
    public static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The default time that a restart may take; it covers the time limits of <see cref="GHelperController"/>.</summary>
    public static readonly TimeSpan DefaultApplyTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long the answer that there is no firmware interface is remembered; the driver can start after the agent.</summary>
    private static readonly TimeSpan MissingFirmwareLifetime = TimeSpan.FromMinutes(5);

    private const string NoHelper = "No user is logged in, or the session helper is not connected.";

    private readonly object _gate = new();
    private readonly WindowsSessionBridge _bridge;
    private readonly IConfigStore _config;
    private readonly AsusLiveControl _live;
    private readonly IGHelperTerminator _terminator;
    private readonly TimeProvider _time;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _applyTimeout;
    private readonly ILogger _logger;
    private GHelperSnapshot? _last;
    private GHelperLiveCapability? _capability;
    private DateTimeOffset _capabilityRead;
    private string? _loggedProblem;
    private volatile bool _applying;

    /// <summary>Creates the provider.</summary>
    /// <param name="bridge">Knows the connection of the SessionHost of the active interactive session.</param>
    /// <param name="config">The settings with the paths that the user set.</param>
    /// <param name="firmware">The ASUS firmware interface.</param>
    /// <param name="terminator">Ends a G-Helper that runs elevated.</param>
    /// <param name="time">The clock.</param>
    /// <param name="queryTimeout">How long a query may take; null uses <see cref="DefaultQueryTimeout"/>.</param>
    /// <param name="applyTimeout">How long a restart may take; null uses <see cref="DefaultApplyTimeout"/>.</param>
    /// <param name="logger">The log; null logs nothing.</param>
    public WindowsGHelperProvider(
        WindowsSessionBridge bridge,
        IConfigStore config,
        IAsusFirmware firmware,
        IGHelperTerminator terminator,
        TimeProvider? time = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? applyTimeout = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(firmware);
        ArgumentNullException.ThrowIfNull(terminator);

        _bridge = bridge;
        _config = config;
        _live = new AsusLiveControl(firmware);
        _terminator = terminator;
        _time = time ?? TimeProvider.System;
        _queryTimeout = queryTimeout ?? DefaultQueryTimeout;
        _applyTimeout = applyTimeout ?? DefaultApplyTimeout;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public bool Supported => true;

    /// <inheritdoc />
    public async Task<GHelperSnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        GHelperPathSettings? paths = Paths();
        bool manual = IsManual(paths);

        // While G-Helper restarts it can neither be found nor read; what was true before is the better answer.
        if (_applying && LastKnown() is { } before)
        {
            return before with { ManualPath = manual };
        }

        SessionConnection? connection = _bridge.ActiveConnection;
        if (connection is null)
        {
            return Unavailable(manual, NoHelper);
        }

        try
        {
            SessionQueryGHelperResponseMessage answer = await connection
                .QueryGHelperAsync(paths?.ExePath, paths?.ConfigPath, _queryTimeout, cancellationToken)
                .ConfigureAwait(false);
            GHelperLiveCapability live = answer.Installed
                ? await ProbeAsync(cancellationToken).ConfigureAwait(false)
                : new GHelperLiveCapability(false, false, null);
            var snapshot = new GHelperSnapshot(
                true,
                answer.Installed,
                manual,
                answer.ProcessId,
                answer.Source,
                answer.ExePath,
                answer.ConfigPath,
                answer.Config,
                live,
                answer.Error);
            lock (_gate)
            {
                _last = snapshot;
                _loggedProblem = null;
            }

            return snapshot;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            LogOnce(exception.Message);
            return Unavailable(manual, "The session helper did not answer: " + exception.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ApplyConfigAsync(IReadOnlyDictionary<string, JsonElement> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);

        const string Action = "change its configuration";
        SessionConnection? connection = _bridge.ActiveConnection;
        if (connection is null)
        {
            return Failed(Action, ErrorCodes.NoSession, NoHelper);
        }

        SessionLog.GHelperRequested(_logger, connection.SessionId, changes.Count);
        _applying = true;
        try
        {
            GHelperPathSettings? paths = Paths();
            SessionApplyGHelperResponseMessage answer = await connection
                .ApplyGHelperAsync(changes, paths?.ExePath, paths?.ConfigPath, _applyTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (!answer.Success && answer.BlockedProcessIds is { Count: > 0 } blocked)
            {
                string? ended = await Task.Run(() => EndAll(blocked, connection.SessionId), cancellationToken).ConfigureAwait(false);
                if (ended is not null)
                {
                    // Once more. G-Helper does not run any more, so the path that it was found by is passed on.
                    answer = await connection
                        .ApplyGHelperAsync(changes, paths?.ExePath ?? ended, paths?.ConfigPath, _applyTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            if (!answer.Success)
            {
                return Failed(Action, answer.ErrorCode ?? ErrorCodes.Internal, answer.Message);
            }

            SessionLog.GHelperApplied(_logger, answer.Message);
            return new ExecutionResult(0, answer.Message, string.Empty);
        }
        catch (TimeoutException)
        {
            return Failed(Action, ErrorCodes.Timeout, "The session helper did not answer in time.");
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return Failed(Action, ErrorCodes.NoSession, "The session helper disconnected: " + exception.Message);
        }
        finally
        {
            _applying = false;
        }
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ApplyLiveAsync(int? performanceMode, int? chargeLimitPercent, CancellationToken cancellationToken)
    {
        // WMI calls are synchronous.
        ExecutionResult result = await Task.Run(() => _live.Apply(performanceMode, chargeLimitPercent), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            SessionLog.GHelperApplied(_logger, result.StandardOutput);
            return result;
        }

        return Failed("change the firmware settings", result.ErrorCode ?? ErrorCodes.Internal, result.StandardError);
    }

    private static bool IsManual(GHelperPathSettings? paths)
    {
        return !string.IsNullOrWhiteSpace(paths?.ExePath) || !string.IsNullOrWhiteSpace(paths?.ConfigPath);
    }

    private GHelperPathSettings? Paths()
    {
        return _config.Effective.GetDocument<AgentSettingsDocument>(ConfigIds.Settings)?.GHelper;
    }

    private GHelperSnapshot? LastKnown()
    {
        lock (_gate)
        {
            return _last;
        }
    }

    private GHelperSnapshot Unavailable(bool manual, string message)
    {
        GHelperSnapshot known = LastKnown()
            ?? new GHelperSnapshot(false, false, manual, null, null, null, null, null, new GHelperLiveCapability(false, false, null), message);
        return known with { Available = false, ManualPath = manual, ProcessId = null, Config = null, Message = message };
    }

    private async Task<GHelperLiveCapability> ProbeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_capability is { } known && (known.Any || now - _capabilityRead < MissingFirmwareLifetime))
            {
                return known;
            }
        }

        GHelperLiveCapability capability = await Task.Run(_live.Probe, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _capability = capability;
            _capabilityRead = now;
        }

        return capability;
    }

    /// <summary>Ends all blocked processes; the answer is the path of the program, or null when one of them still runs.</summary>
    private string? EndAll(IReadOnlyList<int> processIds, int sessionId)
    {
        string? path = null;
        foreach (int processId in processIds)
        {
            string? ended = _terminator.Terminate(processId, sessionId);
            if (ended is null)
            {
                return null;
            }

            SessionLog.GHelperEnded(_logger, processId, sessionId, ended);
            path ??= ended;
        }

        return path;
    }

    private ExecutionResult Failed(string action, string errorCode, string reason)
    {
        SessionLog.GHelperFailed(_logger, action, errorCode, reason);
        return ExecutionResult.Failure(errorCode, reason);
    }

    /// <summary>The state is read regularly, so the same problem is only logged once in a row.</summary>
    private void LogOnce(string problem)
    {
        lock (_gate)
        {
            if (string.Equals(_loggedProblem, problem, StringComparison.Ordinal))
            {
                return;
            }

            _loggedProblem = problem;
        }

        SessionLog.GHelperFailed(_logger, "read its state", ErrorCodes.NoSession, problem);
    }
}
