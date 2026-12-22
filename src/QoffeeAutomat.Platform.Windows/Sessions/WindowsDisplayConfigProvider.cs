using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Displays;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Windows.Sessions;

/// <summary>
/// The <see cref="IDisplayConfigProvider"/> of the Windows agent (PLAN.md S11, D-054, T727). The CCD API needs the desktop of a user, so the
/// service asks the SessionHost of the active console session (<c>query_displays_request</c>, <c>apply_display_config_request</c>). While
/// nobody is logged in the topology reads as unsupported and a change fails with <see cref="ErrorCodes.NoSession"/>; the agent never fails
/// because of it. Every change and its outcome is logged, so a refused profile can be diagnosed from the agent log alone.
/// </summary>
public sealed class WindowsDisplayConfigProvider : IDisplayConfigProvider
{
    /// <summary>The default time that a topology query may take.</summary>
    public static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The default time that applying a topology may take; Windows can need several seconds to switch the modes.</summary>
    public static readonly TimeSpan DefaultApplyTimeout = TimeSpan.FromSeconds(45);

    private readonly WindowsSessionBridge _bridge;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _applyTimeout;
    private readonly ILogger _logger;

    /// <summary>Creates the provider.</summary>
    /// <param name="bridge">Knows the connection of the SessionHost of the active interactive session (console or Remote Desktop).</param>
    /// <param name="queryTimeout">How long a query may take; null uses <see cref="DefaultQueryTimeout"/>.</param>
    /// <param name="applyTimeout">How long applying may take; null uses <see cref="DefaultApplyTimeout"/>.</param>
    /// <param name="logger">The log; null logs nothing.</param>
    public WindowsDisplayConfigProvider(WindowsSessionBridge bridge, TimeSpan? queryTimeout = null, TimeSpan? applyTimeout = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(bridge);

        _bridge = bridge;
        _queryTimeout = queryTimeout ?? DefaultQueryTimeout;
        _applyTimeout = applyTimeout ?? DefaultApplyTimeout;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public bool Supported => true;

    /// <inheritdoc />
    public async Task<DisplayTopologySnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        SessionConnection? connection = _bridge.ActiveConnection;
        if (connection is null)
        {
            return Unavailable();
        }

        try
        {
            SessionQueryDisplaysResponseMessage answer = await connection.QueryDisplaysAsync(_queryTimeout, cancellationToken).ConfigureAwait(false);
            if (!answer.Supported && answer.Error is { Length: > 0 } error)
            {
                SessionLog.DisplayRequestFailed(_logger, "read the topology", error);
            }

            return new DisplayTopologySnapshot(answer.Monitors, null, false, null, answer.Supported);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            SessionLog.DisplayRequestFailed(_logger, "read the topology", exception.Message);
            return Unavailable();
        }
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ApplyAsync(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        string action = validateOnly ? "validate" : "apply";
        SessionConnection? connection = _bridge.ActiveConnection;
        if (connection is null)
        {
            const string NoHelper = "No session helper is connected, so the display configuration cannot be changed.";
            SessionLog.DisplayRequestFailed(_logger, action, NoHelper);
            return ExecutionResult.Failure(ErrorCodes.NoSession, NoHelper);
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            int enabled = monitors.Count(monitor => monitor.Enabled);
            SessionLog.DisplayRequested(_logger, connection.SessionId, action, monitors.Count, enabled);
        }
        try
        {
            SessionApplyDisplayConfigResponseMessage answer = await connection
                .ApplyDisplayConfigAsync(monitors, validateOnly, _applyTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (answer.Success)
            {
                SessionLog.DisplayApplied(_logger, connection.SessionId, action, answer.Message);
                return new ExecutionResult(0, answer.Message, string.Empty);
            }

            string code = answer.ErrorCode ?? ErrorCodes.Internal;
            SessionLog.DisplayRefused(_logger, connection.SessionId, action, code, answer.Message);
            return ExecutionResult.Failure(code, answer.Message);
        }
        catch (TimeoutException)
        {
            const string Late = "The session helper did not answer the display request in time.";
            SessionLog.DisplayRequestFailed(_logger, action, Late);
            return ExecutionResult.Failure(ErrorCodes.Timeout, Late);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            SessionLog.DisplayRequestFailed(_logger, action, exception.Message);
            return ExecutionResult.Failure(ErrorCodes.NoSession, "The session helper disconnected: " + exception.Message);
        }
    }

    private static DisplayTopologySnapshot Unavailable()
    {
        return new DisplayTopologySnapshot([], null, false, null, Supported: false);
    }
}
