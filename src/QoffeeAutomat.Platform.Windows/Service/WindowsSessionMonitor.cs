using System.Runtime.InteropServices;
using System.ServiceProcess;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Windows.Sessions;

namespace QoffeeAutomat.Platform.Windows.Service;

/// <summary>Finds out who is logged in to a session; the seam between the monitor and the Windows terminal services.</summary>
public interface ISessionUserLookup
{
    /// <summary>The id of the session that is attached to the physical console, or null when there is none.</summary>
    /// <returns>The session id.</returns>
    int? GetActiveConsoleSessionId();

    /// <summary>Returns the user of a session.</summary>
    /// <param name="sessionId">The session id.</param>
    /// <returns>The user name, or null when nobody is logged in to the session.</returns>
    string? GetUserName(int sessionId);

    /// <summary>
    /// The id of the active interactive session: the physical console session when a user is logged in there,
    /// otherwise an active Remote Desktop session with a logged-in user, or null when there is none.
    /// </summary>
    /// <returns>The session id.</returns>
    int? GetActiveInteractiveSessionId() => GetActiveConsoleSessionId();
}

/// <summary>The <see cref="ISessionUserLookup"/> backed by the Windows terminal services API.</summary>
public sealed class WtsSessionUserLookup : ISessionUserLookup
{
    private const uint NoSession = 0xFFFFFFFF;
    private const int UserNameInfoClass = 5;
    private const int ServicesSessionId = 0;

    /// <inheritdoc />
    public int? GetActiveConsoleSessionId()
    {
        uint id = WTSGetActiveConsoleSessionId();
        return id == NoSession ? null : (int)id;
    }

    /// <inheritdoc />
    public string? GetUserName(int sessionId)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, (uint)sessionId, UserNameInfoClass, out IntPtr buffer, out _))
        {
            return null;
        }

        try
        {
            string? name = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    /// <summary>
    /// The id of the active interactive session (PLAN.md S11): the physical console session when a user is logged in there,
    /// otherwise the active Remote Desktop session with a logged-in user (the lowest id when there are several), or null.
    /// When a user takes over the console session through Remote Desktop, or logs in through Remote Desktop while nobody is
    /// logged in at the console, <c>WTSGetActiveConsoleSessionId</c> names the empty lock screen of the console; this finds
    /// the session the user actually works in. A disconnected session is never active.
    /// </summary>
    /// <returns>The session id.</returns>
    public int? GetActiveInteractiveSessionId()
    {
        return SelectActiveInteractiveSession(GetActiveConsoleSessionId(), GetUserName, EnumerateSessions);
    }

    /// <summary>
    /// Picks the active interactive session. A logged-in user at the physical console always takes precedence, so a
    /// Remote Desktop session in the background never becomes active while somebody works at the console (fast user
    /// switching). Otherwise the lowest non-zero session that is <see cref="WtsConnectState.Active"/> (never
    /// <see cref="WtsConnectState.Disconnected"/>) and has a logged-in user is picked.
    /// </summary>
    /// <param name="consoleSessionId">The session attached to the physical console, or null.</param>
    /// <param name="userName">Returns the user of a session, or null when nobody is logged in there.</param>
    /// <param name="sessions">Lists the sessions; only called when nobody is logged in at the console.</param>
    /// <returns>The session id, or null when nobody works at the computer.</returns>
    public static int? SelectActiveInteractiveSession(
        int? consoleSessionId,
        Func<int, string?> userName,
        Func<IEnumerable<WtsSessionInfo>> sessions)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(sessions);

        if (consoleSessionId is { } console and not ServicesSessionId && userName(console) is not null)
        {
            return console;
        }

        int? selected = null;
        foreach (WtsSessionInfo session in sessions())
        {
            if (session.SessionId != ServicesSessionId
                && session.State == WtsConnectState.Active
                && (selected is null || session.SessionId < selected)
                && userName(session.SessionId) is not null)
            {
                selected = session.SessionId;
            }
        }

        return selected;
    }

    /// <summary>Lists the sessions of this computer; an empty list when the terminal services cannot be asked.</summary>
    /// <returns>The sessions without their user: the caller asks for the user of the candidates only.</returns>
    private static List<WtsSessionInfo> EnumerateSessions()
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr buffer, out uint count))
        {
            return [];
        }

        try
        {
            int size = Marshal.SizeOf<WtsSessionInfoNative>();
            var sessions = new List<WtsSessionInfo>((int)count);
            for (int index = 0; index < count; index++)
            {
                WtsSessionInfoNative native = Marshal.PtrToStructure<WtsSessionInfoNative>(IntPtr.Add(buffer, index * size));
                sessions.Add(new WtsSessionInfo((int)native.SessionId, (WtsConnectState)native.State, UserName: null));
            }

            return sessions;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out uint bytesReturned);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, uint reserved, uint version, out IntPtr sessions, out uint count);

    [DllImport("wtsapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WTSFreeMemory(IntPtr memory);

#pragma warning disable CS0649 // The fields of the native structure are filled in by Windows.
    [StructLayout(LayoutKind.Sequential)]
    private struct WtsSessionInfoNative
    {
        public uint SessionId;
        public IntPtr WinStationName;
        public int State;
    }
#pragma warning restore CS0649
}

/// <summary>
/// The <see cref="ISessionBridge"/> of the agent as far as the service itself can see (PLAN.md S11): it follows the
/// session change notifications of the control manager (logon, logoff, lock, unlock, console and Remote Desktop connect
/// and disconnect) for the active interactive session (the physical console session when a user is logged in there, or
/// an active Remote Desktop session otherwise) and publishes the user and the lock state.
/// <see cref="PlatformEventPublisher"/> turns the changes into the events <c>user_logged_in</c>,
/// <c>user_logged_out</c>, <c>session_locked</c> and <c>session_unlocked</c>. It runs no commands: the
/// <see cref="SessionState.IsReady"/> flag and <c>RunAsync</c> belong to the SessionHost connection (T302) and stay
/// off until that exists, so every <c>runAs: user</c> run ends with <see cref="ErrorCodes.NoSession"/>.
/// </summary>
public sealed class WindowsSessionMonitor : ISessionBridge
{
    /// <summary>The session of the services; never an interactive session.</summary>
    private const int ServicesSessionId = 0;

    private readonly object _gate = new();
    private readonly ISessionUserLookup _lookup;
    private SessionState _state = SessionState.None;
    private int? _trackedSessionId;

    /// <summary>Creates the monitor and reads who is logged in to the active interactive session now.</summary>
    /// <param name="lookup">Finds the active interactive session and its user.</param>
    public WindowsSessionMonitor(ISessionUserLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        _lookup = lookup;
        Refresh();
    }

    /// <inheritdoc />
    public event EventHandler<SessionStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Raised after every session change notification that can move the active interactive session (logon, logoff, lock,
    /// unlock, console and Remote Desktop connect and disconnect), also when the published state stayed the same: the
    /// session that is active may have changed all the same, for example when a Remote Desktop client takes over the
    /// console session.
    /// </summary>
    public event EventHandler? SessionChanged;

    /// <inheritdoc />
    public SessionState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Handles a session change notification of the control manager.</summary>
    /// <param name="reason">What happened.</param>
    /// <param name="sessionId">The session it happened in.</param>
    public void Handle(SessionChangeReason reason, int sessionId)
    {
        SessionState? changed = null;
        lock (_gate)
        {
            SessionState next = Next(_state, reason, sessionId);
            if (next != _state)
            {
                _state = next;
                changed = next;
            }
        }

        if (changed is { } state)
        {
            StateChanged?.Invoke(this, new SessionStateChangedEventArgs(state));
        }

        if (IsSessionTransition(reason))
        {
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reads the active interactive session again, for example after the service started.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            if (_lookup.GetActiveInteractiveSessionId() is { } active and not ServicesSessionId
                && _lookup.GetUserName(active) is { } user)
            {
                _trackedSessionId = active;

                // The lock state is not known at start; a lock screen shows up with the next notification.
                _state = new SessionState(IsReady: false, user, IsLocked: false, IsUserAdministrator: false);
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MetricDescriptor> DescribeUserMetrics() => [];

    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<string, object?>> SampleUserMetricsAsync(
        IReadOnlyCollection<string> metricIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metricIds);

        IReadOnlyDictionary<string, object?> unavailable = metricIds.Distinct().ToDictionary(id => id, _ => (object?)null);
        return ValueTask.FromResult(unavailable);
    }

    /// <inheritdoc />
    public ValueTask<ExecutionResult> RunAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(ExecutionResult.Failure(
            ErrorCodes.NoSession,
            "No session helper is connected, so commands cannot run in the user's session."));
    }

    private static bool IsSessionTransition(SessionChangeReason reason)
    {
        return reason is SessionChangeReason.SessionLogon
            or SessionChangeReason.SessionLogoff
            or SessionChangeReason.ConsoleConnect
            or SessionChangeReason.ConsoleDisconnect
            or SessionChangeReason.RemoteConnect
            or SessionChangeReason.RemoteDisconnect
            or SessionChangeReason.SessionLock
            or SessionChangeReason.SessionUnlock;
    }

    private SessionState Next(SessionState current, SessionChangeReason reason, int sessionId)
    {
        switch (reason)
        {
            case SessionChangeReason.SessionLogon:
            case SessionChangeReason.ConsoleConnect:
            case SessionChangeReason.RemoteConnect:
                // A Remote Desktop takeover of the console session arrives as ConsoleDisconnect followed by RemoteConnect of
                // the same session: the connect makes it the active interactive session again, unlocked.
                if (sessionId != ServicesSessionId && _lookup.GetActiveInteractiveSessionId() == sessionId
                    && _lookup.GetUserName(sessionId) is { } user)
                {
                    _trackedSessionId = sessionId;
                    return new SessionState(current.IsReady, user, IsLocked: false, current.IsUserAdministrator);
                }

                return current;
            case SessionChangeReason.SessionLogoff when sessionId == _trackedSessionId:
                _trackedSessionId = null;
                return TrackRemaining(sessionId) ?? SessionState.None;
            case SessionChangeReason.SessionLock when sessionId == _trackedSessionId:
                return current with { IsLocked = true };
            case SessionChangeReason.SessionUnlock when sessionId == _trackedSessionId:
                return current with { IsLocked = false };
            case SessionChangeReason.ConsoleDisconnect when sessionId == _trackedSessionId && current.UserName is not null:
            case SessionChangeReason.RemoteDisconnect when sessionId == _trackedSessionId && current.UserName is not null:
                // Fast user switching or a closed Remote Desktop client: the session is still logged in but nobody sits in
                // front of it.
                return current with { IsLocked = true };
            default:
                return current;
        }
    }

    /// <summary>After the tracked session logged off: follows another session that is the active interactive one already.</summary>
    private SessionState? TrackRemaining(int loggedOffSessionId)
    {
        if (_lookup.GetActiveInteractiveSessionId() is { } active and not ServicesSessionId
            && active != loggedOffSessionId
            && _lookup.GetUserName(active) is { } user)
        {
            _trackedSessionId = active;
            return new SessionState(IsReady: false, user, IsLocked: false, IsUserAdministrator: false);
        }

        return null;
    }
}
