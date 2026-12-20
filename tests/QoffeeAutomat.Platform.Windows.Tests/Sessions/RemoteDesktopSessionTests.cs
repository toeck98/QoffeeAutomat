using System.ServiceProcess;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Windows.Service;
using QoffeeAutomat.Platform.Windows.Sessions;

namespace QoffeeAutomat.Platform.Windows.Tests.Sessions;

/// <summary>
/// Remote Desktop and the active interactive session (PLAN.md S11): the physical console session when a user is logged in there,
/// otherwise an active Remote Desktop session. A Remote Desktop takeover of the console session, a fresh Remote Desktop logon and a
/// service start during a Remote Desktop session keep the session ready; a disconnected session and a session in the background of
/// fast user switching never are the active one.
/// </summary>
[Trait("Category", "SessionIpc")]
public sealed class RemoteDesktopSessionTests
{
    private const int Rdp = SessionHarness.SessionId;
    private const int EmptyConsole = RemoteDesktopScenario.EmptyConsoleSessionId;

    private static ProcessLaunchRequest Request() =>
        new("tool", ["--x"], null, new Dictionary<string, string>(), TimeSpan.FromSeconds(30));

    // ---------------------------------------------------------------------------------------------------------------------------
    // The rule that picks the active interactive session.
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_user_at_the_console_takes_precedence_and_the_sessions_are_not_even_listed()
    {
        int? active = WtsSessionUserLookup.SelectActiveInteractiveSession(
            1,
            id => id == 1 ? "bob" : "alice",
            () => throw new InvalidOperationException("The sessions must not be listed while somebody is logged in at the console."));

        Assert.Equal(1, active);
    }

    [Fact]
    public void Without_a_user_at_the_console_the_lowest_active_remote_desktop_session_with_a_user_is_active()
    {
        var users = new Dictionary<int, string> { [3] = "bob", [4] = "carol", [5] = "dave" };
        WtsSessionInfo[] sessions =
        [
            new(0, WtsConnectState.Active, null),
            new(2, WtsConnectState.Connected, null),
            new(5, WtsConnectState.Active, "dave"),
            new(3, WtsConnectState.Disconnected, "bob"),
            new(4, WtsConnectState.Active, "carol"),
            new(6, WtsConnectState.Active, null),
        ];

        int? active = WtsSessionUserLookup.SelectActiveInteractiveSession(2, id => users.GetValueOrDefault(id), () => sessions);

        Assert.Equal(4, active);
    }

    [Fact]
    public void A_disconnected_session_and_the_services_session_are_never_active()
    {
        WtsSessionInfo[] sessions = [new(0, WtsConnectState.Active, "SYSTEM"), new(1, WtsConnectState.Disconnected, "alice")];

        Assert.Null(WtsSessionUserLookup.SelectActiveInteractiveSession(null, id => id == 0 ? "SYSTEM" : "alice", () => sessions));
        Assert.Null(WtsSessionUserLookup.SelectActiveInteractiveSession(0, id => id == 0 ? "SYSTEM" : "alice", () => sessions));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The monitor: the user and the lock state of the active interactive session.
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_remote_desktop_takeover_of_the_console_session_leaves_the_user_logged_in_and_unlocked()
    {
        var lookup = new FakeSessionLookup { Console = Rdp, User = "alice" };
        var monitor = new WindowsSessionMonitor(lookup);
        var states = new List<SessionState>();
        monitor.StateChanged += (_, e) => states.Add(e.State);

        lookup.Console = EmptyConsole;
        lookup.User = null;
        lookup.SetSession(Rdp, WtsConnectState.Disconnected, "alice");
        monitor.Handle(SessionChangeReason.ConsoleDisconnect, Rdp);
        bool lockedInBetween = monitor.State.IsLocked;

        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        monitor.Handle(SessionChangeReason.RemoteConnect, Rdp);

        Assert.True(lockedInBetween);
        Assert.Equal(new SessionState(IsReady: false, "alice", IsLocked: false, IsUserAdministrator: false), monitor.State);
        Assert.Equal([true, false], states.Select(state => state.IsLocked).ToArray());
        Assert.Equal(Rdp, lookup.GetActiveInteractiveSessionId());
    }

    [Fact]
    public void A_fresh_remote_desktop_logon_is_followed_while_nobody_is_logged_in_at_the_console()
    {
        var lookup = new FakeSessionLookup { Console = EmptyConsole, User = null };
        var monitor = new WindowsSessionMonitor(lookup);
        Assert.Equal(SessionState.None, monitor.State);

        lookup.SetSession(Rdp, WtsConnectState.Active, "bob");
        monitor.Handle(SessionChangeReason.SessionLogon, Rdp);
        monitor.Handle(SessionChangeReason.RemoteConnect, Rdp);

        Assert.Equal("bob", monitor.State.UserName);
        Assert.False(monitor.State.IsLocked);

        monitor.Handle(SessionChangeReason.SessionLock, Rdp);
        Assert.True(monitor.State.IsLocked);
    }

    [Fact]
    public void A_closed_remote_desktop_client_locks_the_session_and_it_is_no_longer_active_until_it_reconnects()
    {
        var lookup = new FakeSessionLookup { Console = EmptyConsole, User = null };
        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        var monitor = new WindowsSessionMonitor(lookup);

        lookup.SetSession(Rdp, WtsConnectState.Disconnected, "alice");
        monitor.Handle(SessionChangeReason.RemoteDisconnect, Rdp);

        Assert.Equal("alice", monitor.State.UserName);
        Assert.True(monitor.State.IsLocked);
        Assert.Null(lookup.GetActiveInteractiveSessionId());

        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        monitor.Handle(SessionChangeReason.RemoteConnect, Rdp);

        Assert.False(monitor.State.IsLocked);
    }

    [Fact]
    public void The_service_starting_during_a_remote_desktop_session_finds_its_user_at_once()
    {
        var lookup = new FakeSessionLookup { Console = EmptyConsole, User = null };
        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");

        var monitor = new WindowsSessionMonitor(lookup);

        Assert.Equal("alice", monitor.State.UserName);
        Assert.False(monitor.State.IsLocked);
    }

    [Fact]
    public void A_remote_desktop_session_is_ignored_while_somebody_is_logged_in_at_the_console()
    {
        var lookup = new FakeSessionLookup { Console = 99, User = "bob" };
        var monitor = new WindowsSessionMonitor(lookup);

        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        monitor.Handle(SessionChangeReason.SessionLogon, Rdp);
        monitor.Handle(SessionChangeReason.RemoteConnect, Rdp);

        Assert.Equal(99, lookup.GetActiveInteractiveSessionId());
        Assert.Equal("bob", monitor.State.UserName);
    }

    [Fact]
    public void When_the_tracked_session_logs_off_another_active_interactive_session_is_followed_at_once()
    {
        var lookup = new FakeSessionLookup { Console = EmptyConsole, User = null };
        lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        lookup.SetSession(Rdp + 5, WtsConnectState.Active, "bob");
        var monitor = new WindowsSessionMonitor(lookup);
        Assert.Equal("alice", monitor.State.UserName);

        lookup.RemoveSession(Rdp);
        monitor.Handle(SessionChangeReason.SessionLogoff, Rdp);

        Assert.Equal("bob", monitor.State.UserName);
        Assert.False(monitor.State.IsLocked);

        lookup.RemoveSession(Rdp + 5);
        monitor.Handle(SessionChangeReason.SessionLogoff, Rdp + 5);

        Assert.Equal(SessionState.None, monitor.State);
    }

    [Fact]
    public void Every_session_transition_is_announced_even_when_the_state_stays_the_same()
    {
        var lookup = new FakeSessionLookup();
        var monitor = new WindowsSessionMonitor(lookup);
        int stateChanges = 0;
        int sessionChanges = 0;
        monitor.StateChanged += (_, _) => stateChanges++;
        monitor.SessionChanged += (_, _) => sessionChanges++;

        monitor.Handle(SessionChangeReason.RemoteConnect, SessionHarness.SessionId);
        monitor.Handle(SessionChangeReason.SessionUnlock, 99);
        monitor.Handle(SessionChangeReason.SessionRemoteControl, SessionHarness.SessionId);

        Assert.Equal(0, stateChanges);
        Assert.Equal(2, sessionChanges);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The bridge: the SessionHost of the active interactive session.
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task After_a_remote_desktop_takeover_the_session_host_is_ready_again_and_runs_user_commands()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();
        SessionConnection connection = harness.Bridge.ActiveConnection!;

        RemoteDesktopScenario.TakeOverConsoleSession(harness);

        Assert.Same(connection, harness.Bridge.ActiveConnection);
        Assert.True(harness.Bridge.IsReady);
        Assert.Equal("alice", harness.Bridge.State.UserName);
        Assert.False(harness.Bridge.State.IsLocked);
        Assert.True((await harness.Bridge.RunAsync(Request(), CancellationToken.None)).Succeeded);

        // The moment between the two notifications was reported as a gap, so session_ready comes again.
        await harness.NextSessionReadyAsync();
    }

    [Fact]
    public async Task A_fresh_remote_desktop_logon_starts_the_session_host_and_makes_the_session_ready()
    {
        using var harness = new SessionHarness();
        harness.Monitor.Handle(SessionChangeReason.SessionLogoff, Rdp);
        harness.Lookup.Console = EmptyConsole;
        harness.Lookup.User = null;
        await harness.StartAsync();
        Assert.Equal(SessionState.None, harness.Bridge.State);

        harness.Lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        harness.Native.SetSessions(new WtsSessionInfo(Rdp, WtsConnectState.Active, "alice"));
        foreach (SessionChangeReason reason in new[] { SessionChangeReason.SessionLogon, SessionChangeReason.RemoteConnect })
        {
            harness.Monitor.Handle(reason, Rdp);
            harness.Manager.Handle(reason, Rdp);
        }

        await TestWait.UntilAsync(() => harness.Native.Launches.Any(launch => launch.SessionId == Rdp), "the session host to be started");
        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();

        Assert.True(harness.Bridge.IsReady);
        Assert.Equal(Rdp, harness.Bridge.ActiveConnection!.SessionId);
        Assert.Equal("alice", harness.Bridge.State.UserName);
        Assert.Single(harness.Native.Launches);
    }

    [Fact]
    public async Task A_service_start_during_a_remote_desktop_session_makes_its_session_host_the_active_one()
    {
        using var harness = new SessionHarness();
        harness.Lookup.Console = EmptyConsole;
        harness.Lookup.User = null;
        harness.Lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        harness.Monitor.Refresh();
        await harness.StartAsync();

        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();

        Assert.Equal(Rdp, harness.Bridge.ActiveConnection!.SessionId);
        Assert.Equal("alice", harness.Bridge.State.UserName);
    }

    [Fact]
    public async Task A_disconnected_remote_desktop_session_is_not_the_active_session()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();
        RemoteDesktopScenario.TakeOverConsoleSession(harness);

        RemoteDesktopScenario.Disconnect(harness);

        Assert.Null(harness.Bridge.ActiveConnection);
        Assert.False(harness.Bridge.IsReady);
        Assert.True(harness.Bridge.State.IsLocked);
        Assert.Equal(ErrorCodes.NoSession, (await harness.Bridge.RunAsync(Request(), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_remote_desktop_session_is_not_active_while_somebody_is_logged_in_at_the_console()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();

        // Fast user switching: bob logs in at the console; alice's session goes on in the background, even as an active remote session.
        harness.Lookup.Console = 99;
        harness.Lookup.User = "bob";
        harness.Lookup.SetSession(Rdp, WtsConnectState.Active, "alice");
        harness.Monitor.Handle(SessionChangeReason.SessionLogon, 99);

        Assert.Null(harness.Bridge.ActiveConnection);
        Assert.False(harness.Bridge.IsReady);
        Assert.Equal("bob", harness.Bridge.State.UserName);
        Assert.Equal(ErrorCodes.NoSession, (await harness.Bridge.RunAsync(Request(), CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_session_change_that_leaves_the_monitor_state_alone_still_moves_the_ready_state_of_the_bridge()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        using RunningHost host = harness.StartHost();
        await harness.NextSessionReadyAsync();
        var published = new List<SessionState>();
        harness.Bridge.StateChanged += (_, e) => published.Add(e.State);
        SessionState before = harness.Monitor.State;

        // Another session became the active one; the notification is about a session the monitor does not follow.
        harness.Lookup.Console = 99;
        harness.Lookup.User = "bob";
        harness.Monitor.Handle(SessionChangeReason.SessionUnlock, 99);

        Assert.Equal(before, harness.Monitor.State);
        Assert.Contains(published, state => !state.IsReady);
    }
}
