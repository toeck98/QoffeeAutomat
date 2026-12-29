using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Layout;
using QoffeeAutomat.Ui.Components.Pages.GHelper;
using QoffeeAutomat.Ui.Components.Services;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.GHelper;

/// <summary>The G-Helper page, its editor and its entry in the menu (PLAN.md S11, D-057, T728).</summary>
[Trait("Category", "GHelper")]
public sealed class GHelperPageTests : BunitContext, IAsyncLifetime
{
    private static readonly GHelperStatus Found = new(
        true,
        true,
        true,
        false,
        true,
        true,
        new GHelperLiveCapability(true, true),
        GHelperSources.Process,
        @"C:\Tools\GHelper\GHelper.exe",
        @"C:\Users\me\AppData\Roaming\GHelper\config.json");

    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();

    public GHelperPageTests()
    {
        UiTestSetup.Register(this, _api, _browser);
        _api.GHelper = Found;
        _api.GHelperConfig = new GHelperConfigSnapshot(
            new GHelperProfileSettings(PerformanceMode: 1, GpuMode: GHelperGpuModes.Eco, ChargeLimitPercent: 80),
            Members("""{ "fan_profile_cpu_1": "1E-2D" }"""),
            Members("""{ "performance_mode": 1, "ui_mode": "dark" }"""));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    [Fact]
    public async Task The_menu_entry_appears_only_when_G_Helper_was_found_or_a_path_is_set()
    {
        _api.GHelper = Found with { Installed = false };
        IRenderedComponent<NavMenu> cut = Render<NavMenu>();
        Assert.Empty(cut.FindAll("[data-testid=nav-ghelper]"));
        Assert.Equal(0, _api.GHelperStatusCalls);

        // Signed in, but there is no G-Helper.
        SessionState session = Services.GetRequiredService<SessionState>();
        await cut.InvokeAsync(() => session.RefreshAsync());
        cut.WaitForAssertion(() => Assert.True(_api.GHelperStatusCalls > 0));
        Assert.Empty(cut.FindAll("[data-testid=nav-ghelper]"));

        _api.GHelper = Found with { Installed = false, ManualPath = true };
        Assert.NotEmpty(Render<NavMenu>().FindAll("[data-testid=nav-ghelper]"));

        _api.GHelper = Found;
        Assert.NotEmpty(Render<NavMenu>().FindAll("[data-testid=nav-ghelper]"));

        // An agent that cannot answer does not break the menu.
        _api.GHelperFailure = new ApiException(0, Samples.Problem(0, ApiException.NetworkErrorCode, "The agent cannot be reached."));
        IRenderedComponent<NavMenu> broken = Render<NavMenu>();
        Assert.Empty(broken.FindAll("[data-testid=nav-ghelper]"));
        Assert.NotEmpty(broken.FindAll("a[href='/settings']"));
    }

    [Fact]
    public void Shows_what_was_found_with_the_live_configuration()
    {
        IRenderedComponent<GHelperPage> cut = RenderPage(out _);

        Assert.Contains("GHelper.exe", cut.Find("[data-testid=ghelper-exe]").TextContent, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("[data-testid=ghelper-running]"));
        Assert.Contains("ui_mode", cut.Find("[data-testid=ghelper-live-config]").TextContent, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("[data-testid=ghelper-none]"));
        Assert.Empty(cut.FindAll("[data-testid=ghelper-not-found]"));
    }

    [Fact]
    public void Explains_a_missing_G_Helper_a_missing_user_and_an_unsupported_platform()
    {
        _api.GHelper = Found with { Installed = false, ConfigReadable = false };
        IRenderedComponent<GHelperPage> cut = RenderPage(out _);
        Assert.NotNull(cut.Find("[data-testid=ghelper-not-found]"));
        Assert.NotNull(cut.Find("[data-testid=ghelper-to-settings]"));

        _api.GHelper = Found with { Available = false, ConfigReadable = false };
        cut.Find("[data-testid=ghelper-refresh]").Click();
        cut.WaitForElement("[data-testid=ghelper-unavailable]");

        _api.GHelper = new GHelperStatus(false, false, false, false, false, false, new GHelperLiveCapability(false, false));
        cut.Find("[data-testid=ghelper-refresh]").Click();
        cut.WaitForElement("[data-testid=ghelper-unsupported]");
        Assert.True(cut.Find("[data-testid=ghelper-new]").HasAttribute("disabled"));
    }

    [Fact]
    public void Taking_over_the_current_configuration_fills_a_new_profile()
    {
        IRenderedComponent<GHelperPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=ghelper-new]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-capture]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-captured]");
        dialogs.Find("[data-testid=ghelper-field-id]").Change("work");
        dialogs.Find("[data-testid=ghelper-field-name]").Change("Work");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SavedGHelperProfiles));
        GHelperProfileDocument saved = _api.SavedGHelperProfiles[0];
        Assert.Equal(("work", "Work", GHelperApplyModes.Restart), (saved.Id, saved.Name, saved.ApplyMode));
        Assert.Equal(_api.GHelperConfig!.Settings, saved.Settings);
        Assert.Equal("1E-2D", saved.ExtraConfig!["fan_profile_cpu_1"].GetString());
        cut.WaitForElement("[data-testid=ghelper-card-work]");
        Assert.NotNull(cut.Find("[data-testid=ghelper-notice]"));
    }

    [Fact]
    public void Editing_changes_the_fields_and_keeps_the_rest()
    {
        _api.GHelperProfiles.Add(Profile() with { Settings = new GHelperProfileSettings(PerformanceMode: 5, KeyboardMode: 77), Revision = 3 });
        IRenderedComponent<GHelperPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-ghelper-turbo]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-field-gpu]").Change(GHelperGpuModes.Optimized);
        dialogs.Find("[data-testid=ghelper-field-extra]").Change("""{ "ui_mode": "light", "old": null }""");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SavedGHelperProfiles));
        GHelperProfileDocument saved = _api.SavedGHelperProfiles[0];
        Assert.Equal(new GHelperProfileSettings(PerformanceMode: 5, GpuMode: GHelperGpuModes.Optimized, KeyboardMode: 77), saved.Settings);
        Assert.Equal(["ui_mode", "old"], saved.ExtraConfig!.Keys);
        Assert.Equal(JsonValueKind.Null, saved.ExtraConfig["old"].ValueKind);
    }

    [Fact]
    public void The_editor_refuses_an_empty_profile_broken_JSON_and_limits_without_a_mode()
    {
        IRenderedComponent<GHelperPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);
        cut.Find("[data-testid=ghelper-new]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-dialog-save]").Click();
        string required = dialogs.WaitForElement("[data-testid=ghelper-dialog-error]").TextContent;

        dialogs.Find("[data-testid=ghelper-field-id]").Change("work");
        dialogs.Find("[data-testid=ghelper-field-name]").Change("Work");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();
        string empty = ErrorOtherThan(dialogs, required);

        dialogs.Find("[data-testid=ghelper-field-extra]").Change("{ broken");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();
        string json = ErrorOtherThan(dialogs, empty);

        dialogs.Find("[data-testid=ghelper-field-extra]").Change(string.Empty);
        dialogs.Find("[data-testid=ghelper-field-sustained]").Change("90");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();
        ErrorOtherThan(dialogs, json);
        Assert.Empty(_api.SavedGHelperProfiles);
    }

    [Fact]
    public void A_live_profile_only_has_the_settings_of_the_firmware()
    {
        IRenderedComponent<GHelperPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);
        cut.Find("[data-testid=ghelper-new]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-capture]").Click();
        dialogs.WaitForElement("[data-testid=ghelper-captured]");

        dialogs.Find("[data-testid=ghelper-field-applymode]").Change(GHelperApplyModes.Live);
        dialogs.WaitForElement("[data-testid=ghelper-live-help]");
        Assert.Empty(dialogs.FindAll("[data-testid=ghelper-field-gpu]"));
        Assert.Empty(dialogs.FindAll("[data-testid=ghelper-field-extra]"));
        dialogs.Find("[data-testid=ghelper-field-id]").Change("quiet");
        dialogs.Find("[data-testid=ghelper-field-name]").Change("Quiet");
        dialogs.Find("[data-testid=ghelper-dialog-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SavedGHelperProfiles));
        GHelperProfileDocument saved = _api.SavedGHelperProfiles[0];
        Assert.Equal(GHelperApplyModes.Live, saved.ApplyMode);
        Assert.Equal(new GHelperProfileSettings(PerformanceMode: 1, ChargeLimitPercent: 80), saved.Settings);
        Assert.Null(saved.ExtraConfig);
    }

    [Fact]
    public void Applying_marks_the_profile_as_active()
    {
        _api.GHelperProfiles.Add(Profile());
        _api.GHelperProfiles.Add(Profile("off") with { Enabled = false });
        IRenderedComponent<GHelperPage> cut = RenderPage(out _);
        Assert.Equal("false", cut.Find("[data-testid=ghelper-card-turbo]").GetAttribute("data-active"));
        Assert.True(cut.Find("[data-testid=apply-ghelper-off]").HasAttribute("disabled"));

        cut.Find("[data-testid=apply-ghelper-turbo]").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid=ghelper-card-turbo]").GetAttribute("data-active")));
        Assert.Equal(["turbo"], _api.AppliedGHelperProfiles);
        Assert.NotNull(cut.Find("[data-testid=ghelper-notice]"));
    }

    [Fact]
    public void A_failed_application_is_shown()
    {
        _api.GHelperProfiles.Add(Profile());
        _api.GHelperApplyFailure = new ApiException(409, Samples.Problem(409, "no_session", "No user is logged in."));
        IRenderedComponent<GHelperPage> cut = RenderPage(out _);

        cut.Find("[data-testid=apply-ghelper-turbo]").Click();

        cut.WaitForElement("[data-testid=ghelper-action-failed]");
        Assert.Empty(cut.FindAll("[data-testid=ghelper-notice]"));
        Assert.Empty(cut.FindAll("[data-testid=ghelper-applying]"));
    }

    [Fact]
    public void Without_a_user_only_live_profiles_can_be_applied()
    {
        _api.GHelper = Found with { Available = false, ConfigReadable = false };
        _api.GHelperProfiles.Add(Profile());
        _api.GHelperProfiles.Add(Profile("quiet") with { ApplyMode = GHelperApplyModes.Live });

        IRenderedComponent<GHelperPage> cut = RenderPage(out _);

        Assert.True(cut.Find("[data-testid=apply-ghelper-turbo]").HasAttribute("disabled"));
        Assert.False(cut.Find("[data-testid=apply-ghelper-quiet]").HasAttribute("disabled"));
    }

    private static string ErrorOtherThan(IRenderedComponent<MudDialogProvider> dialogs, string previous)
    {
        string text = previous;
        dialogs.WaitForAssertion(() =>
        {
            text = dialogs.Find("[data-testid=ghelper-dialog-error]").TextContent;
            Assert.NotEqual(previous, text);
        });
        return text;
    }

    private static Dictionary<string, JsonElement> Members(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(member => member.Name, member => member.Value.Clone(), StringComparer.Ordinal);
    }

    private static GHelperProfileDocument Profile(string id = "turbo")
    {
        return new GHelperProfileDocument(DocumentSchema.CurrentVersion, id, "Profile " + id, new GHelperProfileSettings(PerformanceMode: 1), Revision: 1);
    }

    private IRenderedComponent<GHelperPage> RenderPage(out IRenderedComponent<MudDialogProvider> dialogs)
    {
        Render<MudPopoverProvider>();
        dialogs = Render<MudDialogProvider>();
        return Render<GHelperPage>();
    }
}
