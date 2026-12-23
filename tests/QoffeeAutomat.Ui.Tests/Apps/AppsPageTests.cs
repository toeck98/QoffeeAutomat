using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Pages.Apps;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Apps;

/// <summary>bUnit tests for <see cref="AppsPage"/> and <see cref="AppEditorDialog"/> (D-052, T721).</summary>
[Trait("Category", "Apps")]
public sealed class AppsPageTests : BunitContext, IAsyncLifetime
{
    private const string Ellipsis = "…";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();
    private readonly OffsetTimeProvider _clock = new();
    private readonly AppsOptions _options;

    public AppsPageTests()
    {
        UiTestSetup.Register(this, _api, _browser, time: _clock);

        // The page waits on real timers (the clock only shifts the time that deadlines are measured against), so a test that
        // is about the background refresh shortens its interval; the default of seconds would never fire inside a test.
        _options = Services.GetRequiredService<AppsOptions>();
        _options.PollInterval = TimeSpan.FromMilliseconds(20);
        _options.RefreshInterval = TimeSpan.FromHours(1);
        _options.ControlTimeout = TimeSpan.FromSeconds(5);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    [Fact]
    public void Shows_empty_state_when_no_apps_exist()
    {
        IRenderedComponent<AppsPage> cut = RenderPage();
        Assert.NotNull(cut.Find("[data-testid=apps-none]"));
        Assert.Empty(cut.FindAll("[data-testid=apps-list]"));
    }

    [Fact]
    public void Lists_apps_with_live_running_state_and_effective_process_name()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe"));
        _api.Apps.Add(new AppDocument(1, "obs", "OBS Studio", true, true, @"C:\OBS\obs64.exe"));
        _api.AppRunningStates["spotify"] = true;
        _api.AppRunningStates["obs"] = false;

        IRenderedComponent<AppsPage> cut = RenderPage();

        Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
        Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
        Assert.Equal("false", cut.Find("[data-testid=app-card-obs]").GetAttribute("data-running"));
        Assert.Contains("Stopped", cut.Find("[data-testid=app-status-obs]").TextContent, StringComparison.Ordinal);

        Assert.Equal("Stop", RunLabel(cut, "spotify"));
        Assert.True(IsChecked(cut, "toggle-run-spotify"));
        Assert.Equal("Start", RunLabel(cut, "obs"));
        Assert.False(IsChecked(cut, "toggle-run-obs"));
    }

    [Fact]
    public async Task Start_stop_switch_calls_control_api()
    {
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", true);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Contains(("spotify", true), _api.AppControls);
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Equal("Stop", RunLabel(cut, "spotify"));
                Assert.True(IsChecked(cut, "toggle-run-spotify"));
                Assert.Contains("Started", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);
            },
            Patience);

        await SetAsync(cut, "toggle-run-spotify", false);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Contains(("spotify", false), _api.AppControls);
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Equal("Start", RunLabel(cut, "spotify"));
                Assert.False(IsChecked(cut, "toggle-run-spotify"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);
            },
            Patience);
    }

    [Fact]
    public async Task Start_shows_pending_label_until_process_is_running()
    {
        _api.AppControlAppliesImmediately = false;
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", true);

        // The agent accepted the request, but the process is not there yet.
        cut.WaitForAssertion(() => AssertPending(cut, "spotify", "starting"), Patience);
        Assert.Contains(("spotify", true), _api.AppControls);
        Assert.Equal("Starting" + Ellipsis, RunLabel(cut, "spotify"));
        Assert.True(IsChecked(cut, "toggle-run-spotify"));
        Assert.True(Switch(cut, "toggle-run-spotify").HasAttribute("disabled"));
        Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Starting", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Started", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);

        // The page keeps asking while it waits, and keeps waiting while the process does not show.
        int calls = _api.GetAppsCalls;
        cut.WaitForAssertion(() => Assert.True(_api.GetAppsCalls >= calls + 2), Patience);
        AssertPending(cut, "spotify", "starting");
        Assert.DoesNotContain("Started", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);

        // The process is running now: the next read ends the waiting.
        _api.AppRunningStates["spotify"] = true;

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.Equal("Stop", RunLabel(cut, "spotify"));
                Assert.True(IsChecked(cut, "toggle-run-spotify"));
                Assert.False(Switch(cut, "toggle-run-spotify").HasAttribute("disabled"));
                Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Empty(cut.FindAll("[data-testid=app-pending-spotify]"));
                Assert.Contains("Started", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);
            },
            Patience);
    }

    [Fact]
    public async Task Stop_shows_pending_label_until_process_has_ended()
    {
        _api.AppControlAppliesImmediately = false;
        AddSpotify(running: true);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", false);

        cut.WaitForAssertion(() => AssertPending(cut, "spotify", "stopping"), Patience);
        Assert.Equal("Stopping" + Ellipsis, RunLabel(cut, "spotify"));
        Assert.False(IsChecked(cut, "toggle-run-spotify"));
        Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Stopped", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);

        _api.AppRunningStates["spotify"] = false;

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.Equal("Start", RunLabel(cut, "spotify"));
                Assert.False(IsChecked(cut, "toggle-run-spotify"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Contains("Stopped", cut.Find("[data-testid=app-notice]").TextContent, StringComparison.Ordinal);
            },
            Patience);
    }

    [Fact]
    public async Task Start_springs_back_when_process_never_appears()
    {
        _api.AppControlAppliesImmediately = false;
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", true);
        cut.WaitForAssertion(() => AssertPending(cut, "spotify", "starting"), Patience);

        // Past the longest time that the page waits (the stop timeout of an app is at most 60 seconds).
        _clock.Offset = TimeSpan.FromMinutes(5);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.False(IsChecked(cut, "toggle-run-spotify"));
                Assert.False(Switch(cut, "toggle-run-spotify").HasAttribute("disabled"));
                Assert.Equal("Start", RunLabel(cut, "spotify"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Contains("did not start in time", cut.Find("[data-testid=app-timeout]").TextContent, StringComparison.Ordinal);
                Assert.Empty(cut.FindAll("[data-testid=app-notice]"));
            },
            Patience);
    }

    [Fact]
    public async Task Stop_springs_back_when_process_does_not_end()
    {
        _api.AppControlAppliesImmediately = false;
        AddSpotify(running: true);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", false);
        cut.WaitForAssertion(() => AssertPending(cut, "spotify", "stopping"), Patience);

        _clock.Offset = TimeSpan.FromMinutes(5);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.True(IsChecked(cut, "toggle-run-spotify"));
                Assert.Equal("Stop", RunLabel(cut, "spotify"));
                Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Contains("did not stop in time", cut.Find("[data-testid=app-timeout]").TextContent, StringComparison.Ordinal);
            },
            Patience);
    }

    [Fact]
    public async Task Start_failure_springs_switch_back()
    {
        _api.AppControlFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Something broke."));
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", true);

        cut.WaitForAssertion(
            () =>
            {
                Assert.NotNull(cut.Find("[data-testid=app-action-failed]"));
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-pending"));
                Assert.False(IsChecked(cut, "toggle-run-spotify"));
                Assert.False(Switch(cut, "toggle-run-spotify").HasAttribute("disabled"));
                Assert.Equal("Start", RunLabel(cut, "spotify"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Empty(cut.FindAll("[data-testid=app-notice]"));
            },
            Patience);
    }

    [Fact]
    public async Task Stop_failure_springs_switch_back()
    {
        _api.AppControlFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Something broke."));
        AddSpotify(running: true);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", false);

        cut.WaitForAssertion(
            () =>
            {
                Assert.NotNull(cut.Find("[data-testid=app-action-failed]"));
                Assert.True(IsChecked(cut, "toggle-run-spotify"));
                Assert.Equal("Stop", RunLabel(cut, "spotify"));
                Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
            },
            Patience);
    }

    [Fact]
    public async Task Enable_and_expose_switches_persist_updates()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", Revision: 1));

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-expose-spotify", false);

        cut.WaitForAssertion(() =>
        {
            Assert.Single(_api.SavedApps);
            Assert.False(_api.SavedApps[0].ExposeToHa);
            Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-exposed"));
            Assert.False(IsChecked(cut, "toggle-expose-spotify"));
            Assert.True(IsChecked(cut, "toggle-enabled-spotify"));
        });
    }

    [Fact]
    public async Task Enable_and_expose_failure_spring_back()
    {
        _api.AppSaveFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Something broke."));
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", Revision: 1));

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-expose-spotify", false);

        cut.WaitForAssertion(
            () =>
            {
                Assert.NotNull(cut.Find("[data-testid=app-action-failed]"));
                Assert.True(IsChecked(cut, "toggle-expose-spotify"));
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-exposed"));
                Assert.False(Switch(cut, "toggle-expose-spotify").HasAttribute("disabled"));
            },
            Patience);

        await SetAsync(cut, "toggle-enabled-spotify", false);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(2, _api.SavedApps.Count);
                Assert.NotNull(cut.Find("[data-testid=app-action-failed]"));
                Assert.True(IsChecked(cut, "toggle-enabled-spotify"));
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-enabled"));
                Assert.False(Switch(cut, "toggle-enabled-spotify").HasAttribute("disabled"));
            },
            Patience);
    }

    [Fact]
    public void External_state_change_is_picked_up()
    {
        _options.RefreshInterval = TimeSpan.FromMilliseconds(20);
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
        Assert.Equal("Start", RunLabel(cut, "spotify"));

        // Home Assistant (or someone at the PC) starts the app.
        _api.AppRunningStates["spotify"] = true;

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.Contains("Running", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Equal("Stop", RunLabel(cut, "spotify"));
                Assert.True(IsChecked(cut, "toggle-run-spotify"));
            },
            Patience);

        _api.AppRunningStates["spotify"] = false;

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.Contains("Stopped", cut.Find("[data-testid=app-status-spotify]").TextContent, StringComparison.Ordinal);
                Assert.Equal("Start", RunLabel(cut, "spotify"));
                Assert.False(IsChecked(cut, "toggle-run-spotify"));
            },
            Patience);
    }

    [Fact]
    public void A_failing_background_read_keeps_the_list()
    {
        _options.RefreshInterval = TimeSpan.FromMilliseconds(20);
        AddSpotify(running: true);

        IRenderedComponent<AppsPage> cut = RenderPage();
        _api.AppsFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Something broke."));
        int calls = _api.GetAppsCalls;
        cut.WaitForAssertion(() => Assert.True(_api.GetAppsCalls >= calls + 2), Patience);

        Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
        Assert.Empty(cut.FindAll("[data-testid=error-message]"));
    }

    [Fact]
    public async Task The_refresh_pauses_while_the_tab_is_hidden()
    {
        _options.RefreshInterval = TimeSpan.FromMilliseconds(20);
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        cut.WaitForAssertion(() => Assert.True(_api.GetAppsCalls >= 3), Patience);

        await _browser.SetVisibleAsync(false);
        int hiddenCalls = _api.GetAppsCalls;
        await Task.Delay(200);
        Assert.Equal(hiddenCalls, _api.GetAppsCalls);

        // Shown again: the state is read at once and the loop goes on.
        _api.AppRunningStates["spotify"] = true;
        await _browser.SetVisibleAsync(true);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
                Assert.True(_api.GetAppsCalls >= hiddenCalls + 3);
            },
            Patience);
    }

    [Fact]
    public async Task Polling_stops_after_dispose()
    {
        _options.RefreshInterval = TimeSpan.FromMilliseconds(20);
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        cut.WaitForAssertion(() => Assert.True(_api.GetAppsCalls >= 3), Patience);
        Assert.Equal(1, _browser.ActiveSubscriptions);

        await DisposeComponentsAsync();

        // Nothing reads the apps for a page that is gone, however often the clock moves.
        int calls = _api.GetAppsCalls;
        for (int round = 0; round < 3; round++)
        {
            _clock.Offset += TimeSpan.FromMinutes(1);
            await Task.Delay(100);
        }

        Assert.Equal(calls, _api.GetAppsCalls);
        Assert.Equal(0, _browser.ActiveSubscriptions);
    }

    [Fact]
    public async Task Polling_stops_after_dispose_while_a_start_is_pending()
    {
        _api.AppControlAppliesImmediately = false;
        AddSpotify(running: false);

        IRenderedComponent<AppsPage> cut = RenderPage();
        await SetAsync(cut, "toggle-run-spotify", true);
        cut.WaitForAssertion(() => AssertPending(cut, "spotify", "starting"), Patience);

        await DisposeComponentsAsync();

        int calls = _api.GetAppsCalls;
        _clock.Offset = TimeSpan.FromMinutes(5);
        await Task.Delay(200);

        Assert.Equal(calls, _api.GetAppsCalls);
    }

    [Fact]
    public void Editor_shows_the_effective_process_name_live_while_typing()
    {
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();
        Assert.Equal(string.Empty, dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));

        dialogs.Find("[data-testid=app-field-executable]").Input("\"C:\\Program Files\\Spotify\\Spotify.exe\"");
        Assert.Equal("Spotify", dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));
        Assert.Contains("Spotify", dialogs.Find("[data-testid=app-effective-process-name]").TextContent, StringComparison.Ordinal);

        dialogs.Find("[data-testid=app-field-process-name]").Input("Worker.exe");
        Assert.Equal("Worker", dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));

        dialogs.Find("[data-testid=app-field-process-name]").Input(string.Empty);
        Assert.Equal("Spotify", dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));
    }

    [Fact]
    public void Editor_has_a_single_process_name_input()
    {
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();

        Assert.Single(dialogs.FindAll("[data-testid=app-field-process-name]"));
        Assert.Empty(dialogs.FindAll("[data-testid=app-process-picker]"));
        Assert.Single(dialogs.FindComponents<MudAutocomplete<string>>());
    }

    [Fact]
    public async Task Editor_loads_running_processes_and_picking_one_fills_the_process_name()
    {
        _api.RunningProcesses.AddRange(["Alpha", "notepad", "Zeta"]);
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();
        Assert.Equal(1, _api.RunningProcessRequests);

        IRenderedComponent<MudAutocomplete<string>> picker = dialogs.FindComponent<MudAutocomplete<string>>();
        await dialogs.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync("notepad.exe"));

        dialogs.WaitForAssertion(() =>
        {
            Assert.Equal("notepad", dialogs.Find("[data-testid=app-field-process-name]").GetAttribute("value"));
            Assert.Equal("notepad", dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));
        });
    }

    [Fact]
    public void Typing_a_custom_process_name_that_is_not_running_is_saved_as_typed()
    {
        _api.RunningProcesses.AddRange(["Alpha", "notepad"]);
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();

        dialogs.Find("[data-testid=app-field-id]").Change("worker");
        dialogs.Find("[data-testid=app-field-name]").Input("Worker");
        dialogs.Find("[data-testid=app-field-executable]").Input(@"C:\Apps\launcher.exe");
        dialogs.Find("[data-testid=app-field-process-name]").Input("MyCustomWorker");
        dialogs.Find("[data-testid=app-dialog-save]").Click();

        dialogs.WaitForAssertion(() =>
        {
            AppDocument saved = Assert.Single(_api.SavedApps);
            Assert.Equal("MyCustomWorker", saved.ProcessName);
        });
    }

    [Fact]
    public void Editing_an_app_pre_populates_the_process_name_field()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", ProcessName: "SpotifyWorker", Revision: 1));
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-app-spotify]").Click();

        dialogs.WaitForElement("[data-testid=app-field-process-name]");
        Assert.Equal("SpotifyWorker", dialogs.Find("[data-testid=app-field-process-name]").GetAttribute("value"));
        Assert.Equal("SpotifyWorker", dialogs.Find("[data-testid=app-effective-process-name]").GetAttribute("data-value"));
    }

    [Fact]
    public void Refresh_button_reloads_the_running_process_list()
    {
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();
        Assert.Equal(1, _api.RunningProcessRequests);

        dialogs.Find("[data-testid=app-process-refresh]").Click();

        dialogs.WaitForAssertion(() => Assert.Equal(2, _api.RunningProcessRequests));
    }

    [Fact]
    public void Saving_strips_quotes_from_the_executable_and_exe_from_the_process_name()
    {
        IRenderedComponent<MudDialogProvider> dialogs = OpenNewAppDialog();

        dialogs.Find("[data-testid=app-field-id]").Change("spotify");
        dialogs.Find("[data-testid=app-field-name]").Input("Spotify");
        dialogs.Find("[data-testid=app-field-executable]").Input("\"C:\\Program Files\\Spotify\\Spotify.exe\"");
        dialogs.Find("[data-testid=app-field-process-name]").Input("\"Spotify.EXE\"");
        dialogs.Find("[data-testid=app-dialog-save]").Click();

        dialogs.WaitForAssertion(() =>
        {
            AppDocument saved = Assert.Single(_api.SavedApps);
            Assert.Equal(@"C:\Program Files\Spotify\Spotify.exe", saved.Executable);
            Assert.Equal("Spotify", saved.ProcessName);
        });
    }

    [Fact]
    public void New_app_dialog_defaults_to_no_dedicated_home_assistant_switch()
    {
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=app-new]").Click();

        dialogs.WaitForElement("[data-testid=app-field-expose]");
        Assert.False(IsOn(dialogs, "app-field-expose"));
        Assert.True(IsOn(dialogs, "app-field-enabled"));
    }

    [Fact]
    public void App_dialog_explains_what_the_dedicated_switch_does()
    {
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=app-new]").Click();

        dialogs.WaitForElement("[data-testid=app-expose-help]");
        string help = dialogs.Find("[data-testid=app-expose-help]").TextContent;
        Assert.Contains("dedicated switch", help, StringComparison.Ordinal);
        Assert.Contains("central app launcher", help, StringComparison.Ordinal);
        Assert.Contains("toggle_app", help, StringComparison.Ordinal);
    }

    [Fact]
    public void Editing_an_exposed_app_keeps_its_saved_switch_setting()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", Revision: 1));
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-app-spotify]").Click();

        dialogs.WaitForElement("[data-testid=app-field-expose]");
        Assert.True(IsOn(dialogs, "app-field-expose"));
    }

    [Fact]
    public void Editing_an_app_without_a_dedicated_switch_keeps_it_off()
    {
        _api.Apps.Add(new AppDocument(1, "obs", "OBS Studio", true, false, @"C:\OBS\obs64.exe", Revision: 1));
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-app-obs]").Click();

        dialogs.WaitForElement("[data-testid=app-field-expose]");
        Assert.False(IsOn(dialogs, "app-field-expose"));
    }

    [Fact]
    public void Saving_a_new_app_with_the_default_does_not_expose_it_to_home_assistant()
    {
        IRenderedComponent<AppsPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);
        cut.Find("[data-testid=app-new]").Click();
        dialogs.WaitForElement("[data-testid=app-field-id]");

        dialogs.Find("[data-testid=app-field-id]").Change("notepad");
        dialogs.Find("[data-testid=app-field-name]").Input("Notepad");
        dialogs.Find("[data-testid=app-field-executable]").Input(@"C:\Windows\System32\notepad.exe");
        dialogs.Find("[data-testid=app-dialog-save]").Click();

        cut.WaitForAssertion(() =>
        {
            AppDocument saved = Assert.Single(_api.SavedApps);
            Assert.Equal("notepad", saved.Id);
            Assert.False(saved.ExposeToHa);
            Assert.True(saved.Enabled);
        });
    }

    private void AddSpotify(bool running)
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", Revision: 1));
        _api.AppRunningStates["spotify"] = running;
    }

    /// <summary>A switch of the page; the test id sits on the input or on its wrapper, so the innermost match wins.</summary>
    private static IElement Switch(IRenderedComponent<AppsPage> cut, string testId)
    {
        var matches = cut.FindAll($"[data-testid={testId}], [data-testid={testId}] input");
        return matches[^1];
    }

    private static bool IsChecked(IRenderedComponent<AppsPage> cut, string testId) => Switch(cut, testId).HasAttribute("checked");

    /// <summary>The user changes a switch of the page.</summary>
    private static Task SetAsync(IRenderedComponent<AppsPage> cut, string testId, bool value)
    {
        return Switch(cut, testId).ChangeAsync(new ChangeEventArgs { Value = value });
    }

    /// <summary>The text next to the run switch of an app: Start, Stop, or what is going on.</summary>
    private static string RunLabel(IRenderedComponent<AppsPage> cut, string id)
    {
        return cut.Find($"[data-testid=run-switch-{id}]").TextContent.Trim();
    }

    /// <summary>The app waits for a start or a stop: the card says so, the switch is busy and the progress circle spins.</summary>
    private static void AssertPending(IRenderedComponent<AppsPage> cut, string id, string state)
    {
        Assert.Equal("true", cut.Find($"[data-testid=app-card-{id}]").GetAttribute("data-pending"));
        Assert.Equal(state, cut.Find($"[data-testid=run-switch-{id}]").GetAttribute("data-state"));
        Assert.NotNull(cut.Find($"[data-testid=app-pending-{id}]"));
        Assert.True(Switch(cut, $"toggle-run-{id}").HasAttribute("disabled"));
    }

    /// <summary>Whether a switch of the dialog is on; the test id sits on the input or on its wrapper, so the innermost match wins.</summary>
    private static bool IsOn(IRenderedComponent<MudDialogProvider> dialogs, string testId)
    {
        var matches = dialogs.FindAll($"[data-testid={testId}], [data-testid={testId}] input");
        return matches[^1].HasAttribute("checked");
    }

    private IRenderedComponent<MudDialogProvider> OpenNewAppDialog()
    {
        Render<MudPopoverProvider>();
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<AppsPage> page = Render<AppsPage>();
        page.WaitForElement("[data-testid=app-new]").Click();
        dialogs.WaitForElement("[data-testid=app-field-executable]");
        return dialogs;
    }

    private IRenderedComponent<AppsPage> RenderPage() => RenderPage(out _);

    private IRenderedComponent<AppsPage> RenderPage(out IRenderedComponent<MudDialogProvider> dialogs)
    {
        Render<MudPopoverProvider>();
        dialogs = Render<MudDialogProvider>();
        return Render<AppsPage>();
    }
}
