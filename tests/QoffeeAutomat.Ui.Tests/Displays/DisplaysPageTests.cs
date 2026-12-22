using Bunit;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Controls;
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

    [Fact]
    public void A_refused_profile_shows_the_reason_of_windows_below_the_translated_message()
    {
        const string Reason = "Windows does not accept this display configuration: Falscher Parameter (Win32 error 87, ERROR_INVALID_PARAMETER).";
        _api.DisplayProfiles.Add(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "tvmode", "TV", TvMode, Enabled: true, ExposeToHa: true, Revision: 3));
        _api.DisplayApplyFailure = new ApiException(409, new ApiProblem("about:blank", "Conflict", 409, Reason, "invalid_vars"));
        IRenderedComponent<DisplaysPage> cut = RenderPage();

        cut.Find("[data-testid=apply-display-tvmode]").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(cut.Find("[data-testid=displays-action-failed]"));
            Assert.DoesNotContain("Win32", cut.Find("[data-testid=error-message]").TextContent, StringComparison.Ordinal);
            Assert.Equal(Reason, cut.Find("[data-testid=error-detail]").TextContent.Trim());
        });
    }

    [Fact]
    public void An_error_without_a_translation_shows_its_detail_once()
    {
        var error = new ApiException(409, new ApiProblem("about:blank", "Conflict", 409, "The session helper disconnected.", "something_new"));

        IRenderedComponent<ErrorDisplay> cut = Render<ErrorDisplay>(parameters => parameters.Add(p => p.Error, error));

        Assert.Equal("The session helper disconnected.", cut.Find("[data-testid=error-message]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=error-detail]"));
    }

    [Fact]
    public void The_preview_draws_the_rotated_monitor_of_the_real_setup_upright()
    {
        _api.CurrentDisplays = new DisplayTopologySnapshot([.. DeskLive], "deskmode_2screens", false, null, true);

        IRenderedComponent<DisplaysPage> cut = RenderPage();

        AngleSharp.Dom.IElement tv = cut.Find("[data-testid=displays-current-preview] [data-testid=preview-monitor-8453]");
        AngleSharp.Dom.IElement dell = cut.Find("[data-testid=displays-current-preview] [data-testid=preview-monitor-8449]");
        Assert.Equal("landscape", tv.GetAttribute("data-orientation"));
        Assert.Equal("portrait", dell.GetAttribute("data-orientation"));
        Assert.Contains("1920×1080", dell.TextContent, StringComparison.Ordinal);
        Assert.Contains("270°", dell.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Making_another_monitor_primary_moves_the_whole_layout_instead_of_stacking_two_monitors_at_0_0()
    {
        _api.DisplayProfiles.Add(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "deskmode_2screens", "Desk", DeskMode, Enabled: true, ExposeToHa: true, Revision: 1));
        IRenderedComponent<DisplaysPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-display-deskmode_2screens]").Click();
        dialogs.WaitForElement("[data-testid=monitor-primary-1]").Click();
        dialogs.Find("[data-testid=display-dialog-save]").Click();

        cut.WaitForAssertion(() =>
        {
            DisplayProfileDocument saved = Assert.Single(_api.SavedDisplayProfiles);
            DisplayMonitorConfig tv = saved.Monitors[0];
            DisplayMonitorConfig dell = saved.Monitors[1];
            Assert.True(dell.Primary);
            Assert.False(tv.Primary);
            Assert.Equal((0, 0), (dell.X, dell.Y));
            Assert.Equal((-3840, -116), (tv.X, tv.Y));

            // Sizes, rates and rotation are saved as they were, so the profile still matches what Windows reports.
            Assert.Equal((1920, 1080, 270, 119.982), (dell.Width, dell.Height, dell.Rotation, dell.RefreshRateHz));
        });
    }

    [Fact]
    public void Switching_on_a_monitor_that_would_cover_another_one_moves_it_to_the_right_edge()
    {
        // The SAMSUNG is off at 0,0, on top of the TCL; switched on it goes right of the DELL, which stands upright (1080 wide).
        DisplayMonitorConfig[] monitors = [DeskMode[0], DeskMode[1], DeskMode[2] with { X = 0, Y = 0 }];
        _api.DisplayProfiles.Add(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "three", "Three", monitors, Enabled: true, ExposeToHa: true, Revision: 1));
        IRenderedComponent<DisplaysPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-display-three]").Click();
        dialogs.WaitForElement("[data-testid=monitor-enabled-2]").Change(true);
        dialogs.Find("[data-testid=display-dialog-save]").Click();

        cut.WaitForAssertion(() =>
        {
            DisplayMonitorConfig samsung = Assert.Single(_api.SavedDisplayProfiles).Monitors[2];
            Assert.True(samsung.Enabled);
            Assert.False(samsung.Primary);
            Assert.Equal((3840 + 1080, 0), (samsung.X, samsung.Y));
        });
    }

    private IRenderedComponent<DisplaysPage> RenderPage() => RenderPage(out _);

    private IRenderedComponent<DisplaysPage> RenderPage(out IRenderedComponent<MudDialogProvider> dialogs)
    {
        Render<MudPopoverProvider>();
        dialogs = Render<MudDialogProvider>();
        return Render<DisplaysPage>();
    }

    private const string TclPath = @"\\?\DISPLAY#TCL9653#5&210cbdce&0&UID8453#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string DellPath = @"\\?\DISPLAY#DELA101#5&210cbdce&0&UID8449#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string SamsungPath = @"\\?\DISPLAY#SAM721B#5&210cbdce&0&UID8448#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    /// <summary>The live topology of a real PC: a TCL TV, a DELL AW2518HF turned by 270° (reported as 1920×1080) and a SAMSUNG TV that is off.</summary>
    private static readonly DisplayMonitorLive[] DeskLive =
    [
        new(TclPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120, 0, 125, true, null, [100, 125, 150], true),
        new(DellPath, "DELL AW2518HF", 8449, 44048, 41217, true, false, 3840, 116, 1920, 1080, 119.982, 270, 125, false, null, [100, 125], true),
        new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, false, false, 5760, 0, 3840, 2160, 60, 0, null, null, null, [], false),
    ];

    /// <summary>The profile <c>deskmode_2screens</c> of that PC.</summary>
    private static readonly DisplayMonitorConfig[] DeskMode =
    [
        new(TclPath, "Beyond TV", 8453, 27728, 38483, true, true, 0, 0, 3840, 2160, 120, 0, 125, true),
        new(DellPath, "DELL AW2518HF", 8449, 44048, 41217, true, false, 3840, 116, 1920, 1080, 119.982, 270, 125, false),
        new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, false, false, 5760, 0, 3840, 2160, 60, 0),
    ];

    /// <summary>The profile <c>tvmode</c> of that PC.</summary>
    private static readonly DisplayMonitorConfig[] TvMode =
    [
        new(SamsungPath, "SAMSUNG", 8448, 11596, 29211, true, true, 0, 0, 3840, 2160, 120, 0, 200, true),
        new(DellPath, "DELL AW2518HF", 8449, 44048, 41217, false, false, 3840, 116, 1920, 1080, 60, 0),
        new(TclPath, "Beyond TV", 8453, 27728, 38483, false, false, 5760, 0, 3840, 2160, 60, 0),
    ];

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
