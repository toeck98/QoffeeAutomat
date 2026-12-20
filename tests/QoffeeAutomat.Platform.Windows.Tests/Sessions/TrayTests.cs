using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Commands;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Core.Updates;
using QoffeeAutomat.Platform.Windows.Sessions;
using QoffeeAutomat.SessionHost.Ipc;
using QoffeeAutomat.SessionHost.Tray;

namespace QoffeeAutomat.Platform.Windows.Tests.Sessions;

/// <summary>
/// The tray icon (PLAN.md S11, T310): what the icon shows for each state, and the loop between the icon, the SessionHost
/// client, the pipe and the agent's global pause flag. The Windows Forms shell itself needs a desktop and is checked by hand
/// (open item O-06); everything else runs here through a real named pipe and a fake shell.
/// </summary>
[Trait("Category", "Tray")]
public sealed class TrayTests
{
    private static SessionTrayStateMessage State(
        bool paused = false,
        int paired = 1,
        int connected = 1,
        bool show = true,
        string? url = "http://127.0.0.1:8480/",
        string name = "Gaming-PC")
    {
        return new SessionTrayStateMessage(name, paused, paired, connected, show, url);
    }

    [Fact]
    public void The_icon_stays_hidden_until_the_agent_reports_a_state()
    {
        TrayView view = TrayPresenter.Present(null, connected: true);

        Assert.False(view.Visible);
        Assert.False(view.CanPause);
        Assert.False(view.CanResume);
        Assert.False(view.CanOpenUi);
    }

    [Fact]
    public void The_setting_that_hides_the_icon_hides_it_in_every_state()
    {
        Assert.False(TrayPresenter.Present(State(show: false), connected: true).Visible);
        Assert.False(TrayPresenter.Present(State(show: false, paused: true), connected: true).Visible);
        Assert.False(TrayPresenter.Present(State(show: false), connected: false).Visible);
    }

    [Fact]
    public void A_paired_agent_with_a_link_shows_the_connected_icon_with_the_name_in_the_tooltip()
    {
        TrayView view = TrayPresenter.Present(State(), connected: true);

        Assert.True(view.Visible);
        Assert.Equal(TrayIconState.Connected, view.Icon);
        Assert.Equal("Gaming-PC: connected to Home Assistant", view.Tooltip);
        Assert.True(view.CanOpenUi);
        Assert.True(view.CanPause);
        Assert.False(view.CanResume);
        Assert.Equal(new Uri("http://127.0.0.1:8480/"), view.UiUri);
    }

    [Fact]
    public void A_paired_agent_that_nobody_is_connected_to_still_shows_the_connected_icon()
    {
        TrayView view = TrayPresenter.Present(State(connected: 0), connected: true);

        Assert.Equal(TrayIconState.Connected, view.Icon);
        Assert.Equal("Gaming-PC: paired, Home Assistant not connected", view.Tooltip);
    }

    [Fact]
    public void An_agent_without_a_paired_client_shows_the_not_paired_icon()
    {
        TrayView view = TrayPresenter.Present(State(paired: 0, connected: 0), connected: true);

        Assert.Equal(TrayIconState.NotPaired, view.Icon);
        Assert.Equal("Gaming-PC: not paired with Home Assistant", view.Tooltip);
    }

    [Fact]
    public void A_paused_agent_shows_the_paused_icon_and_offers_resume_instead_of_pause()
    {
        TrayView paired = TrayPresenter.Present(State(paused: true), connected: true);
        TrayView unpaired = TrayPresenter.Present(State(paused: true, paired: 0, connected: 0), connected: true);

        foreach (TrayView view in new[] { paired, unpaired })
        {
            Assert.Equal(TrayIconState.Paused, view.Icon);
            Assert.EndsWith("commands paused", view.Tooltip, StringComparison.Ordinal);
            Assert.False(view.CanPause);
            Assert.True(view.CanResume);
        }
    }

    [Fact]
    public void While_the_agent_is_away_the_icon_is_grey_and_only_the_about_box_works()
    {
        TrayView view = TrayPresenter.Present(State(), connected: false);

        Assert.True(view.Visible);
        Assert.Equal(TrayIconState.Disconnected, view.Icon);
        Assert.Equal("Gaming-PC: agent not reachable", view.Tooltip);
        Assert.False(view.CanOpenUi);
        Assert.False(view.CanPause);
        Assert.False(view.CanResume);
    }

    [Fact]
    public void A_long_agent_name_cannot_make_the_tooltip_longer_than_the_notification_area_allows()
    {
        TrayView view = TrayPresenter.Present(State(name: new string('x', 300)), connected: true);

        Assert.Equal(TrayPresenter.MaxTooltipLength, view.Tooltip.Length);
        Assert.EndsWith("...", view.Tooltip, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8480/", true)]
    [InlineData("http://localhost:8480/", true)]
    [InlineData("http://[::1]:8480/", true)]
    [InlineData("https://127.0.0.1:8480/", false)]
    [InlineData("http://192.168.1.20:8480/", false)]
    [InlineData("http://example.com/", false)]
    [InlineData("http://user:pass@127.0.0.1:8480/", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("calc.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Open_UI_opens_only_loopback_http_addresses(string? url, bool accepted)
    {
        Assert.Equal(accepted, TrayPresenter.ParseUiUrl(url) is not null);
    }

    [Fact]
    public async Task The_icon_follows_the_agent_and_the_menu_pauses_and_resumes_the_commands_of_every_source()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var pause = new AgentPause();
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 0, 0, true, "http://127.0.0.1:8480/"));
        using var service = new TrayStateService(h.Manager, h.Bridge, pause, source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50));
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell));
        using TrayCoordinator tray = coordinator!;

        // The agent reports the state after the handshake: not paired yet.
        await TestWait.UntilAsync(() => shell.Last is { Visible: true, Icon: TrayIconState.NotPaired }, "the not paired icon");
        Assert.Equal("Gaming-PC: not paired with Home Assistant", shell.Last!.Tooltip);

        // Pairing and a link connection change the icon without a click.
        source.Status = source.Status with { PairedClients = 1, ConnectedClients = 1 };
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Connected }, "the connected icon");

        // Pause commands: the agent's flag is set, which is what /status reports and what the engine rejects with 'paused'.
        shell.ChoosePause(true);
        await TestWait.UntilAsync(() => pause.IsPaused, "the global pause");
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Paused, CanResume: true }, "the paused icon");

        // Resume commands.
        shell.ChoosePause(false);
        await TestWait.UntilAsync(() => !pause.IsPaused, "the resumed commands");
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Connected, CanPause: true }, "the connected icon again");

        // The pause flag changed elsewhere (the API) shows in the icon as well.
        pause.SetPaused(true);
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Paused }, "the icon of a pause set elsewhere");

        // The setting trayIcon: false removes the icon.
        source.Status = source.Status with { ShowTrayIcon = false };
        await TestWait.UntilAsync(() => shell.Last is { Visible: false }, "the hidden icon");

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_session_helper_that_is_not_in_the_console_session_cannot_pause_the_commands()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var pause = new AgentPause();
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/"));
        using var service = new TrayStateService(h.Manager, h.Bridge, pause, source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50));
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Connected }, "the connected icon");

        // Another session became the console: the helper of this one is only a background session now.
        h.Lookup.Console = 99;
        shell.ChoosePause(true);

        await TestWait.UntilAsync(
            () => h.Logger.Entries.Any(entry => entry.Message.Contains("not the session of the console", StringComparison.Ordinal)),
            "the refusal in the log");
        Assert.False(pause.IsPaused);
        Assert.True(shell.Last!.CanPause);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task After_a_remote_desktop_takeover_the_helper_of_the_session_can_pause_and_install_updates()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var pause = new AgentPause();
        var native = new FakeElevatedNativeApi { TokenStatus = ElevatedTokenStatus.Available };
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/", true, "1.2.0", true));
        var actions = new RecordingUpdateActions();
        using var service = new TrayStateService(
            h.Manager, h.Bridge, pause, source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50), new FakeUpdateStatusSource(), actions, native);
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell, isAdministrator: true));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { CanInstallUpdate: true }, "the install entry");

        // The user connects through Remote Desktop; the console shows only an empty lock screen now.
        RemoteDesktopScenario.TakeOverConsoleSession(h);
        shell.ChoosePause(true);
        await TestWait.UntilAsync(() => pause.IsPaused, "the global pause");
        shell.ChooseUpdateAction(SessionTrayUpdateActions.Install);
        await TestWait.UntilAsync(() => actions.Installs == 1, "the installation");

        Assert.Equal([SessionHarness.SessionId], native.OpenedSessions);
        Assert.DoesNotContain(h.Logger.Entries, entry => entry.Message.Contains("not the session of the console", StringComparison.Ordinal));

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_remote_desktop_session_behind_a_user_at_the_console_or_a_disconnected_one_cannot_pause_or_update()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var pause = new AgentPause();
        var native = new FakeElevatedNativeApi { TokenStatus = ElevatedTokenStatus.Available };
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/", true, "1.2.0", true));
        var actions = new RecordingUpdateActions();
        using var service = new TrayStateService(
            h.Manager, h.Bridge, pause, source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50), new FakeUpdateStatusSource(), actions, native);
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell, isAdministrator: true));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { CanInstallUpdate: true }, "the install entry");

        // The Remote Desktop client closed: the session is disconnected and never the active one.
        RemoteDesktopScenario.TakeOverConsoleSession(h);
        RemoteDesktopScenario.Disconnect(h);
        shell.ChoosePause(true);
        await TestWait.UntilAsync(
            () => h.Logger.Entries.Any(entry => entry.Message.Contains("not the session of the console", StringComparison.Ordinal)),
            "the refusal of the disconnected session");

        // Fast user switching: somebody logged in at the console; the remote session is a background session even while active.
        h.Lookup.Console = 99;
        h.Lookup.User = "bob";
        h.Lookup.SetSession(SessionHarness.SessionId, WtsConnectState.Active, "alice");
        h.Monitor.Handle(System.ServiceProcess.SessionChangeReason.SessionLogon, 99);
        shell.ChoosePause(true);
        shell.ChooseUpdateAction(SessionTrayUpdateActions.Install);
        await TestWait.UntilAsync(
            () => h.Logger.Entries.Count(entry => entry.Message.Contains("not the session of the console", StringComparison.Ordinal)) >= 3,
            "the refusals of the background session");

        Assert.False(pause.IsPaused);
        Assert.Equal(0, actions.Installs);
        Assert.Empty(native.OpenedSessions);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_request_without_a_connection_to_the_agent_is_not_sent()
    {
        using var h = new SessionHarness();
        SessionHostClient? client = null;
        using RunningHost host = h.StartHost(beforeStart: created => client = created);

        // Nothing listens on the pipe: the harness was never started.
        bool sent = await client!.RequestPauseAsync(true);

        Assert.False(sent);
    }

    [Fact]
    public void A_newer_release_adds_the_badge_a_tooltip_hint_and_the_install_entry()
    {
        TrayView view = TrayPresenter.Present(UpdateState(), connected: true);

        Assert.True(view.HasUpdateBadge);
        Assert.Equal("1.2.0", view.LatestVersion);
        Assert.True(view.CanCheckForUpdates);
        Assert.True(view.CanInstallUpdate);
        Assert.Equal("Gaming-PC: connected to Home Assistant - update v1.2.0 available", view.Tooltip);

        // The badge does not replace the status: the icon still says connected.
        Assert.Equal(TrayIconState.Connected, view.Icon);
    }

    [Fact]
    public void Without_a_newer_release_there_is_no_badge_and_no_install_entry_but_checking_works()
    {
        TrayView view = TrayPresenter.Present(State(), connected: true);

        Assert.False(view.HasUpdateBadge);
        Assert.Null(view.LatestVersion);
        Assert.True(view.CanCheckForUpdates);
        Assert.False(view.CanInstallUpdate);
        Assert.DoesNotContain("update", view.Tooltip, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_agent_that_cannot_update_itself_or_a_user_who_may_not_gets_the_badge_but_no_install_entry()
    {
        TrayView unsupported = TrayPresenter.Present(UpdateState(canInstall: false), connected: true);
        TrayView standardUser = TrayPresenter.Present(UpdateState(), connected: true, canInstallUpdates: false);

        foreach (TrayView view in new[] { unsupported, standardUser })
        {
            Assert.True(view.HasUpdateBadge);
            Assert.False(view.CanInstallUpdate);
            Assert.Contains("update v1.2.0 available", view.Tooltip, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void While_the_agent_is_away_nothing_about_updates_is_offered()
    {
        TrayView view = TrayPresenter.Present(UpdateState(), connected: false);

        Assert.False(view.HasUpdateBadge);
        Assert.False(view.CanCheckForUpdates);
        Assert.False(view.CanInstallUpdate);
        Assert.Equal("Gaming-PC: agent not reachable", view.Tooltip);
    }

    [Fact]
    public void The_update_hint_survives_a_long_agent_name_and_the_tooltip_stays_within_the_limit()
    {
        TrayView view = TrayPresenter.Present(UpdateState(name: new string('x', 300)), connected: true);

        Assert.Equal(TrayPresenter.MaxTooltipLength, view.Tooltip.Length);
        Assert.EndsWith("... - update v1.2.0 available", view.Tooltip, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.3.0-rc.1+build5", "1.3.0-rc.1+build5")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("1.2.0 & calc", null)]
    [InlineData("1.2.0\nInstall everything", null)]
    [InlineData("1.2.0.1.2.0.1.2.0.1.2.0.1.2.0.1.2.0.1.2.0", null)]
    public void The_version_from_the_agent_is_cleaned_before_it_reaches_the_menu(string? version, string? expected)
    {
        Assert.Equal(expected, TrayPresenter.CleanVersion(version));
        TrayView view = TrayPresenter.Present(UpdateState(version: version), connected: true);
        Assert.Equal(expected is not null, view.HasUpdateBadge);
        Assert.Equal(expected, view.LatestVersion);
    }

    [Fact]
    public async Task A_release_that_the_checker_finds_reaches_the_icon_at_once_and_the_menu_requests_are_carried_out()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var native = new FakeElevatedNativeApi { TokenStatus = ElevatedTokenStatus.Available };
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/"));
        var updates = new FakeUpdateStatusSource();
        var actions = new RecordingUpdateActions();

        // The refresh interval of an hour proves that the change notification, not the periodic read, updates the icon.
        using var service = new TrayStateService(
            h.Manager, h.Bridge, new AgentPause(), source, TimeProvider.System, h.Logger, TimeSpan.FromHours(1), updates, actions, native);
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell, isAdministrator: true));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { Icon: TrayIconState.Connected }, "the connected icon");
        Assert.False(shell.Last!.HasUpdateBadge);

        source.Status = source.Status with { UpdateAvailable = true, LatestVersion = "1.2.0", CanInstallUpdate = true };
        updates.RaiseChanged();
        await TestWait.UntilAsync(() => shell.Last is { HasUpdateBadge: true, CanInstallUpdate: true, LatestVersion: "1.2.0" }, "the update badge");

        shell.ChooseUpdateAction(SessionTrayUpdateActions.Check);
        await TestWait.UntilAsync(() => actions.Checks == 1, "the check");
        Assert.Equal(0, actions.Installs);
        Assert.Empty(native.OpenedSessions);

        shell.ChooseUpdateAction(SessionTrayUpdateActions.Install);
        await TestWait.UntilAsync(() => actions.Installs == 1, "the installation");
        Assert.Equal([SessionHarness.SessionId], native.OpenedSessions);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_standard_user_cannot_start_the_installation_even_when_the_helper_offers_the_menu_entry()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var native = new FakeElevatedNativeApi { TokenStatus = ElevatedTokenStatus.NoLinkedToken };
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/", true, "1.2.0", true));
        var actions = new RecordingUpdateActions();
        using var service = new TrayStateService(
            h.Manager, h.Bridge, new AgentPause(), source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50), new FakeUpdateStatusSource(), actions, native);
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell, isAdministrator: true));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { CanInstallUpdate: true }, "the install entry");

        shell.ChooseUpdateAction(SessionTrayUpdateActions.Install);

        await TestWait.UntilAsync(
            () => h.Logger.Entries.Any(entry => entry.Message.Contains("the user is not an administrator", StringComparison.Ordinal)),
            "the refusal in the log");
        Assert.Equal(0, actions.Installs);

        // Checking is harmless and stays open to the console user.
        shell.ChooseUpdateAction(SessionTrayUpdateActions.Check);
        await TestWait.UntilAsync(() => actions.Checks == 1, "the check");

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_session_helper_that_is_not_in_the_console_session_cannot_check_or_install_updates()
    {
        using var h = new SessionHarness();
        await h.StartAsync();
        var native = new FakeElevatedNativeApi { TokenStatus = ElevatedTokenStatus.Available };
        var source = new FakeTrayStatusSource(new TrayStatus("Gaming-PC", 1, 1, true, "http://127.0.0.1:8480/", true, "1.2.0", true));
        var actions = new RecordingUpdateActions();
        using var service = new TrayStateService(
            h.Manager, h.Bridge, new AgentPause(), source, TimeProvider.System, h.Logger, TimeSpan.FromMilliseconds(50), new FakeUpdateStatusSource(), actions, native);
        await service.StartAsync(CancellationToken.None);
        using var shell = new FakeTrayShell();
        TrayCoordinator? coordinator = null;
        h.StartHost(beforeStart: client => coordinator = new TrayCoordinator(client, shell, isAdministrator: true));
        using TrayCoordinator tray = coordinator!;
        await TestWait.UntilAsync(() => shell.Last is { CanInstallUpdate: true }, "the install entry");

        // Another session became the console: the helper of this one is only a background session now.
        h.Lookup.Console = 99;
        shell.ChooseUpdateAction(SessionTrayUpdateActions.Install);
        shell.ChooseUpdateAction(SessionTrayUpdateActions.Check);

        await TestWait.UntilAsync(
            () => h.Logger.Entries.Count(entry => entry.Message.Contains("not the session of the console", StringComparison.Ordinal)) >= 2,
            "both refusals in the log");
        Assert.Equal(0, actions.Installs);
        Assert.Equal(0, actions.Checks);
        Assert.Empty(native.OpenedSessions);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_update_request_without_a_connection_to_the_agent_is_not_sent()
    {
        using var h = new SessionHarness();
        SessionHostClient? client = null;
        using RunningHost host = h.StartHost(beforeStart: created => client = created);

        bool sent = await client!.RequestUpdateActionAsync(SessionTrayUpdateActions.Check);

        Assert.False(sent);
    }

    private static SessionTrayStateMessage UpdateState(string? version = "1.2.0", bool canInstall = true, string name = "Gaming-PC")
    {
        return State(name: name) with { UpdateAvailable = true, LatestVersion = version, CanInstallUpdate = canInstall };
    }

    private sealed class FakeUpdateStatusSource : IUpdateStatusSource
    {
        public event EventHandler? Changed;

        public UpdateStatus Current { get; } = new("1.1.0");

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class RecordingUpdateActions : ITrayUpdateActions
    {
        private int _checks;
        private int _installs;

        public int Checks => Volatile.Read(ref _checks);

        public int Installs => Volatile.Read(ref _installs);

        public Task CheckForUpdatesAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _checks);
            return Task.CompletedTask;
        }

        public Task InstallUpdateAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _installs);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTrayStatusSource : ITrayStatusSource
    {
        private TrayStatus _status;

        public FakeTrayStatusSource(TrayStatus status)
        {
            _status = status;
        }

        public TrayStatus Status
        {
            get => Volatile.Read(ref _status);
            set => Volatile.Write(ref _status, value);
        }

        public ValueTask<TrayStatus> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Status);
    }

    private sealed class FakeTrayShell : ITrayShell
    {
        private TrayView? _last;

        public event EventHandler<TrayPauseRequestedEventArgs>? PauseRequested;

        public event EventHandler<TrayUpdateActionRequestedEventArgs>? UpdateActionRequested;

        public event EventHandler? OpenUiRequested;

        public TrayView? Last => Volatile.Read(ref _last);

        public Uri? Opened { get; private set; }

        public void Update(TrayView view)
        {
            Volatile.Write(ref _last, view);
        }

        public void OpenBrowser(Uri address)
        {
            Opened = address;
        }

        public void ChooseOpenUi()
        {
            OpenUiRequested?.Invoke(this, EventArgs.Empty);
        }

        public void ChoosePause(bool paused)
        {
            PauseRequested?.Invoke(this, new TrayPauseRequestedEventArgs(paused));
        }

        public void ChooseUpdateAction(string action)
        {
            UpdateActionRequested?.Invoke(this, new TrayUpdateActionRequestedEventArgs(action));
        }

        public void Dispose()
        {
        }
    }
}
