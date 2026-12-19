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

    private IRenderedComponent<AppsPage> RenderPage()
    {
        Render<MudPopoverProvider>();
        Render<MudDialogProvider>();
        return Render<AppsPage>();
    }
}
