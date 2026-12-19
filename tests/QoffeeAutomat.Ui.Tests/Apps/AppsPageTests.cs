using Bunit;
using MudBlazor;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Pages.Apps;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Apps;

/// <summary>bUnit tests for <see cref="AppsPage"/> and <see cref="AppEditorDialog"/> (D-052, T721).</summary>
[Trait("Category", "Apps")]
public sealed class AppsPageTests : BunitContext, IAsyncLifetime
{
    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();

    public AppsPageTests()
    {
        UiTestSetup.Register(this, _api, _browser);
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
    }

    [Fact]
    public async Task Start_stop_switch_calls_control_api()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe"));
        _api.AppRunningStates["spotify"] = false;

        IRenderedComponent<AppsPage> cut = RenderPage();
        var input = cut.Find("[data-testid=toggle-run-spotify]");
        await input.ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(("spotify", true), _api.AppControls);
            Assert.Equal("true", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-running"));
        });
    }

    [Fact]
    public async Task Enable_and_expose_switches_persist_updates()
    {
        _api.Apps.Add(new AppDocument(1, "spotify", "Spotify", true, true, @"C:\Apps\Spotify\Spotify.exe", Revision: 1));

        IRenderedComponent<AppsPage> cut = RenderPage();
        await cut.Find("[data-testid=toggle-expose-spotify]").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = false });

        cut.WaitForAssertion(() =>
        {
            Assert.Single(_api.SavedApps);
            Assert.False(_api.SavedApps[0].ExposeToHa);
            Assert.Equal("false", cut.Find("[data-testid=app-card-spotify]").GetAttribute("data-exposed"));
        });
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
        dialogs.Find("[data-testid=app-field-name]").Change("Spotify");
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

    private IRenderedComponent<MudDialogProvider> OpenNewAppDialog()
    {
        Render<MudPopoverProvider>();
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<AppsPage> page = Render<AppsPage>();
        page.WaitForElement("[data-testid=app-new]").Click();
        dialogs.WaitForElement("[data-testid=app-field-executable]");
        return dialogs;
    }

    private IRenderedComponent<AppsPage> RenderPage()
    {
        Render<MudPopoverProvider>();
        Render<MudDialogProvider>();
        return Render<AppsPage>();
    }
}
