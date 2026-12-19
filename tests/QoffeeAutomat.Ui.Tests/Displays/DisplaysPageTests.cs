using Bunit;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Pages.Displays;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Displays;

/// <summary>The Displays page and visual monitor editor (PLAN.md S11, D-054, T727).</summary>
[Trait("Category", "Displays")]
public sealed class DisplaysPageTests : BunitContext, IAsyncLifetime
{
    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();

    public DisplaysPageTests()
    {
        UiTestSetup.Register(this, _api, _browser);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    [Fact]
    public void Shows_live_monitor_preview_and_empty_profile_message()
    {
        IRenderedComponent<DisplaysPage> cut = RenderPage();

        Assert.NotNull(cut.Find("[data-testid=displays-current-preview] svg"));
        Assert.Equal(2, cut.FindAll("[data-testid=displays-current-preview] g.qa-display-box").Count);
        Assert.NotNull(cut.Find("[data-testid=preview-inactive-monitors]"));
        Assert.NotNull(cut.Find("[data-testid=displays-none]"));
    }

    [Fact]
    public void Capturing_current_setup_saves_a_new_profile()
    {
        IRenderedComponent<DisplaysPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=displays-capture]").Click();
        dialogs.WaitForElement("[data-testid=display-field-id]");

        dialogs.Find("[data-testid=display-field-id]").Change("gaming");
        dialogs.Find("[data-testid=display-field-name]").Change("Gaming");
        dialogs.Find("[data-testid=display-dialog-save]").Click();

        cut.WaitForAssertion(() =>
        {
            DisplayProfileDocument saved = Assert.Single(_api.SavedDisplayProfiles);
            Assert.Equal("gaming", saved.Id);
            Assert.Equal("Gaming", saved.Name);
            Assert.Equal(3, saved.Monitors.Count);
        });
    }

    [Fact]
    public void Applying_a_profile_shows_pending_banner_and_keep_confirms_it()
    {
        _api.DisplayProfiles.Add(SampleProfile("work", "Work"));
        IRenderedComponent<DisplaysPage> cut = RenderPage();

        cut.Find("[data-testid=apply-display-work]").Click();

        cut.WaitForAssertion(() =>
        {
            (string id, int? confirmSeconds) = Assert.Single(_api.AppliedDisplayProfiles);
            Assert.Equal("work", id);
            Assert.Equal(DisplayNames.DefaultConfirmSeconds, confirmSeconds);
            Assert.NotNull(cut.Find("[data-testid=displays-pending]"));
        });

        cut.Find("[data-testid=displays-confirm]").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, _api.DisplayConfirmCalls);
            Assert.Empty(cut.FindAll("[data-testid=displays-pending]"));
        });
    }

    [Fact]
    public void Reverting_a_pending_change_calls_revert_endpoint()
    {
        _api.DisplayProfiles.Add(SampleProfile("couch", "Couch TV"));
        IRenderedComponent<DisplaysPage> cut = RenderPage();

        cut.Find("[data-testid=apply-display-couch]").Click();
        cut.WaitForElement("[data-testid=displays-revert]").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, _api.DisplayRevertCalls);
            Assert.Empty(cut.FindAll("[data-testid=displays-pending]"));
        });
    }

    [Fact]
    public void Overwriting_a_profile_saves_current_monitors()
    {
        _api.DisplayProfiles.Add(SampleProfile("work", "Work"));
        IRenderedComponent<DisplaysPage> cut = RenderPage();

        cut.Find("[data-testid=overwrite-display-work]").Click();

        cut.WaitForAssertion(() =>
        {
            DisplayProfileDocument saved = Assert.Single(_api.SavedDisplayProfiles);
            Assert.Equal("work", saved.Id);
            Assert.Equal(3, saved.Monitors.Count);
        });
    }

    [Fact]
    public void Unsupported_platform_shows_notice_and_disables_apply()
    {
        _api.CurrentDisplays = new DisplayTopologySnapshot([], null, false, null, false);
        _api.DisplayProfiles.Add(SampleProfile("work", "Work"));

        IRenderedComponent<DisplaysPage> cut = RenderPage();

        Assert.NotNull(cut.Find("[data-testid=displays-unsupported]"));
        Assert.True(cut.Find("[data-testid=apply-display-work]").HasAttribute("disabled"));
    }

    private IRenderedComponent<DisplaysPage> RenderPage() => RenderPage(out _);

    private IRenderedComponent<DisplaysPage> RenderPage(out IRenderedComponent<MudDialogProvider> dialogs)
    {
        Render<MudPopoverProvider>();
        dialogs = Render<MudDialogProvider>();
        return Render<DisplaysPage>();
    }

    private static DisplayProfileDocument SampleProfile(string id, string name) => new(
        DocumentSchema.CurrentVersion,
        id,
        name,
        [
            new DisplayMonitorConfig(@"\\?\DISPLAY#DEL0001#1", "Dell U2723QE", 1, 0x10AC, 0xA001, true, true, 0, 0, 2560, 1440, 144, 0, 100, true),
        ],
        Enabled: true,
        ExposeToHa: true,
        Revision: 1);
}
