using Bunit;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Pages.Settings;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Settings;

/// <summary>
/// The settings page (T407) against a fake agent: the form shows the saved settings, a save sends the draft against the
/// revision that was read, a changed port shows that a restart is required and offers it, the remote UI switch explains itself,
/// and the password is changed with its own form.
/// </summary>
[Trait("Category", "Settings")]
public sealed class SettingsPageTests : BunitContext, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();

    public SettingsPageTests()
    {
        UiTestSetup.Register(this, _api, _browser);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // MudBlazor's PointerEventsNoneService is only IAsyncDisposable, so the context must be disposed asynchronously.
    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    [Fact]
    public void The_form_shows_the_saved_settings()
    {
        _api.Settings = new AgentSettingsDocument(
            DocumentSchema.CurrentVersion,
            "Study PC",
            UiPort: 9000,
            LinkPort: 9001,
            RemoteUi: true,
            TrayIcon: false,
            Logging: new LoggingSettings("warning"),
            Retention: new RetentionSettings(30, 90),
            Revision: 3);

        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.Equal("Study PC", cut.Find("[data-testid=setting-name] input").GetAttribute("value"));
        Assert.Equal("9000", cut.Find("[data-testid=setting-uiport] input").GetAttribute("value"));
        Assert.Equal("9001", cut.Find("[data-testid=setting-linkport] input").GetAttribute("value"));
        Assert.Equal("30", cut.Find("[data-testid=setting-runhistorydays] input").GetAttribute("value"));
        Assert.Equal("90", cut.Find("[data-testid=setting-auditlogdays] input").GetAttribute("value"));
        Assert.Equal("true", cut.Find("[data-testid=setting-remoteui]").GetAttribute("data-checked"));
        Assert.Equal("false", cut.Find("[data-testid=setting-tray]").GetAttribute("data-checked"));
        Assert.Equal("warning", cut.Find("[data-testid=setting-loglevel] option[selected]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-testid=restart-required]"));
    }

    [Fact]
    public void Saving_sends_the_draft_against_the_revision_that_was_read()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-name] input").Change("Office PC");
        cut.Find("[data-testid=setting-loglevel]").Change("debug");
        cut.Find("[data-testid=setting-runhistorydays] input").Change("14");
        cut.Find("[data-testid=setting-tray] input").Change(false);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        AgentSettingsDocument put = _api.SettingsPuts[0];
        Assert.Equal("Office PC", put.Name);
        Assert.Equal("debug", put.Logging?.Level);
        Assert.Equal(14, put.Retention?.RunHistoryDays);
        Assert.False(put.TrayIcon);
        Assert.Equal(3, put.Revision);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=notice]")), Patience);
        Assert.Empty(cut.FindAll("[data-testid=restart-required]"));
    }

    [Fact]
    public void The_paths_of_G_Helper_are_saved_and_removed_again_when_they_are_empty()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-ghelper-exe] input").Change(@" D:\Tools\GHelper.exe ");
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.Equal(new GHelperPathSettings(@"D:\Tools\GHelper.exe"), _api.SettingsPuts[0].GHelper);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=notice]")), Patience);

        cut.Find("[data-testid=setting-ghelper-exe] input").Change(string.Empty);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, _api.SettingsPuts.Count), Patience);
        Assert.Null(_api.SettingsPuts[1].GHelper);
    }

    [Fact]
    public void Changing_a_port_shows_that_a_restart_is_required_and_offers_to_restart_the_agent()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-linkport] input").Change("9443");
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restart-required]")), Patience);
        Assert.Equal(9443, _api.SettingsPuts[0].LinkPort);
        Assert.Equal(0, _api.Restarts);

        cut.Find("[data-testid=restart-agent]").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _api.Restarts), Patience);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restarting]")), Patience);
        Assert.Empty(cut.FindAll("[data-testid=restart-required]"));
    }

    [Fact]
    public void Switching_remote_ui_on_also_requires_a_restart()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-remoteui] input").Change(true);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restart-required]")), Patience);
        Assert.True(_api.SettingsPuts[0].RemoteUi);
    }

    [Fact]
    public void The_remote_ui_switch_explains_what_it_does_and_warns_when_it_is_on()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.Contains("link port", cut.Find("[data-testid=remoteui-explanation]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=remoteui-warning]"));

        cut.Find("[data-testid=setting-remoteui] input").Change(true);

        Assert.Contains("strong password", cut.Find("[data-testid=remoteui-warning]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_hardware_sensors_are_off_by_default_and_the_driver_warning_is_always_shown()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.Equal("false", cut.Find("[data-testid=setting-hardware]").GetAttribute("data-checked"));
        Assert.Contains("PawnIO", cut.Find("[data-testid=hardware-warning]").TextContent, StringComparison.Ordinal);
        Assert.Equal(HardwareSensorStates.Off, cut.Find("[data-testid=hardware-status]").GetAttribute("data-state"));
    }

    [Fact]
    public void Switching_the_hardware_sensors_on_is_saved_and_the_status_is_shown()
    {
        _api.HardwareSensors = new HardwareSensorStatus(true, true, HardwareSensorStates.DriverMissing, "PawnIO", false, 4, "The driver is missing.");
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-hardware] input").Change(true);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.True(_api.SettingsPuts[0].EffectiveHardwareSensorsEnabled);
        Assert.Equal(HardwareSensorStates.DriverMissing, cut.Find("[data-testid=hardware-status]").GetAttribute("data-state"));
        Assert.Contains("4", cut.Find("[data-testid=hardware-count]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Switching_the_hardware_sensors_off_removes_the_setting()
    {
        _api.Settings = new AgentSettingsDocument(DocumentSchema.CurrentVersion, "Study PC", HardwareSensors: new HardwareSensorSettings(true), Revision: 3);
        IRenderedComponent<SettingsPage> cut = RenderPage();
        Assert.Equal("true", cut.Find("[data-testid=setting-hardware]").GetAttribute("data-checked"));

        cut.Find("[data-testid=setting-hardware] input").Change(false);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.False(_api.SettingsPuts[0].EffectiveHardwareSensorsEnabled);
    }

    [Fact]
    public void A_restart_that_the_agent_refuses_shows_the_error_and_keeps_the_offer()
    {
        _api.RestartFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Cannot restart."));
        IRenderedComponent<SettingsPage> cut = RenderPage();
        cut.Find("[data-testid=setting-uiport] input").Change("9100");
        cut.Find("[data-testid=settings-save]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=restart-agent]")), Patience);

        cut.Find("[data-testid=restart-agent]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=action-failed]")), Patience);
        Assert.Contains("Cannot restart.", cut.Find("[data-testid=error-message]").TextContent, StringComparison.Ordinal);
        Assert.NotNull(cut.Find("[data-testid=restart-agent]"));
        Assert.Empty(cut.FindAll("[data-testid=restarting]"));
    }

    [Fact]
    public void A_refused_save_shows_the_validation_errors_and_no_restart_offer()
    {
        _api.SettingsPutFailure = new ApiException(
            422,
            Samples.Problem(422, "validation_failed", "Invalid.", new ApiValidationError("/linkPort", "conflict", "uiPort and linkPort must differ.")));
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-linkport] input").Change("8480");
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=action-failed]")), Patience);
        Assert.Contains("/linkPort", cut.Find(".qa-error-list").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=restart-required]"));
    }

    [Fact]
    public void Settings_that_cannot_be_read_show_the_error_and_no_form()
    {
        _api.SettingsFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Something broke."));

        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.NotNull(cut.Find("[data-testid=error-display]"));
        Assert.Empty(cut.FindAll("[data-testid=settings-form]"));
        Assert.NotNull(cut.Find("[data-testid=password-form]"));
    }

    [Fact]
    public void The_password_is_changed_with_the_current_and_the_new_password()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=password-current] input").Change("old-secret");
        cut.Find("[data-testid=password-new] input").Change("new-secret");
        cut.Find("[data-testid=password-repeat] input").Change("new-secret");
        cut.Find("[data-testid=password-save]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-changed]")), Patience);
        ChangePasswordRequest request = Assert.Single(_api.PasswordChanges);
        Assert.Equal("old-secret", request.CurrentPassword);
        Assert.Equal("new-secret", request.NewPassword);
        Assert.Equal(string.Empty, cut.Find("[data-testid=password-new] input").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public void Passwords_that_differ_are_not_sent()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=password-current] input").Change("old-secret");
        cut.Find("[data-testid=password-new] input").Change("new-secret");
        cut.Find("[data-testid=password-repeat] input").Change("other");
        cut.Find("[data-testid=password-save]").Click();

        Assert.NotNull(cut.Find("[data-testid=password-failed]"));
        Assert.Empty(_api.PasswordChanges);
    }

    [Fact]
    public void A_wrong_current_password_shows_the_error()
    {
        _api.PasswordFailure = new ApiException(403, Samples.Problem(403, "invalid_credentials", "The password is wrong."));
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=password-current] input").Change("nope");
        cut.Find("[data-testid=password-new] input").Change("new-secret");
        cut.Find("[data-testid=password-repeat] input").Change("new-secret");
        cut.Find("[data-testid=password-save]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-failed]")), Patience);
        Assert.Contains("wrong", cut.Find("[data-testid=password-form] [data-testid=error-message]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=password-changed]"));
    }

    [Fact]
    public void Check_on_start_toggle_is_only_enabled_when_automatic_updates_are_on_and_manual_check_always_works()
    {
        _api.OnCheckForUpdates = () => new UpdateStatusResponse(
            Supported: true,
            InstalledVersion: "1.0.0",
            LatestVersion: "1.2.0",
            UpdateAvailable: true,
            ReleaseUrl: "https://github.com/toeck98/QoffeeAutomat/releases/tag/v1.2.0",
            CheckedAt: DateTimeOffset.UtcNow);
        IRenderedComponent<SettingsPage> cut = RenderPage();

        // Both switches start enabled by default.
        Assert.Equal("false", cut.Find("[data-testid=setting-updates-on-start]").GetAttribute("data-disabled"));
        Assert.Equal("true", cut.Find("[data-testid=setting-updates-on-start]").GetAttribute("data-checked"));

        // Turning off automatic updates disables the startup check switch.
        cut.Find("[data-testid=setting-updates] input").Change(false);
        Assert.Equal("true", cut.Find("[data-testid=setting-updates-on-start]").GetAttribute("data-disabled"));

        // Turning automatic updates back on re-enables the startup check switch; toggling it off saves CheckOnStart = false.
        cut.Find("[data-testid=setting-updates] input").Change(true);
        Assert.Equal("false", cut.Find("[data-testid=setting-updates-on-start]").GetAttribute("data-disabled"));
        cut.Find("[data-testid=setting-updates-on-start] input").Change(false);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.False(_api.SettingsPuts[0].EffectiveUpdateCheckOnStart);
        Assert.True(_api.SettingsPuts[0].EffectiveUpdateCheck);

        // Manual check works via the button and renders the available release.
        cut.Find("[data-testid=updates-check]").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=updates-available]")), Patience);
        Assert.Equal(1, _api.UpdateCheckCalls);
        Assert.Contains("1.2.0", cut.Find("[data-testid=updates-available]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_auto_install_switch_is_off_by_default_explains_itself_and_needs_the_update_check()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.Equal("false", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-checked"));
        Assert.Equal("false", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-disabled"));
        Assert.Contains("no command is running", cut.Find("[data-testid=setting-updates-auto-install-help]").TextContent, StringComparison.Ordinal);

        // Without the check nothing finds a release to install, so the switch is disabled.
        cut.Find("[data-testid=setting-updates] input").Change(false);
        Assert.Equal("true", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-disabled"));

        cut.Find("[data-testid=setting-updates] input").Change(true);
        Assert.Equal("false", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-disabled"));
    }

    [Fact]
    public void Turning_the_auto_install_switch_on_is_saved_and_a_saved_value_survives_other_changes()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=setting-updates-auto-install] input").Change(true);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.True(_api.SettingsPuts[0].EffectiveAutoInstallUpdates);
        Assert.True(_api.SettingsPuts[0].Updates!.AutoInstall);
        Assert.True(_api.SettingsPuts[0].EffectiveUpdateCheck);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-checked")), Patience);

        // Saving again with another change keeps the switch; the interval that the page does not edit is kept too.
        cut.Find("[data-testid=setting-updates-on-start] input").Change(false);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, _api.SettingsPuts.Count), Patience);
        Assert.True(_api.SettingsPuts[1].EffectiveAutoInstallUpdates);
        Assert.False(_api.SettingsPuts[1].EffectiveUpdateCheckOnStart);
    }

    [Fact]
    public void Turning_the_auto_install_switch_off_again_leaves_no_trace_in_the_document()
    {
        _api.Settings = new AgentSettingsDocument(DocumentSchema.CurrentVersion, "Study PC", Updates: new UpdateSettings(AutoInstall: true), Revision: 1);
        IRenderedComponent<SettingsPage> cut = RenderPage();
        Assert.Equal("true", cut.Find("[data-testid=setting-updates-auto-install]").GetAttribute("data-checked"));

        cut.Find("[data-testid=setting-updates-auto-install] input").Change(false);
        cut.Find("[data-testid=settings-save]").Click();

        cut.WaitForAssertion(() => Assert.Single(_api.SettingsPuts), Patience);
        Assert.False(_api.SettingsPuts[0].EffectiveAutoInstallUpdates);
        Assert.Null(_api.SettingsPuts[0].Updates);
    }

    [Fact]
    public void An_available_release_offers_install_now_which_asks_the_agent_to_update()
    {
        _api.UpdateStatus = new UpdateStatusResponse(
            Supported: true,
            InstalledVersion: "1.0.0",
            LatestVersion: "2.0.0",
            UpdateAvailable: true,
            ReleaseUrl: "https://github.com/toeck98/QoffeeAutomat/releases/tag/v2.0.0",
            CheckedAt: DateTimeOffset.UtcNow);
        IRenderedComponent<SettingsPage> cut = RenderPage();
        Assert.NotNull(cut.Find("[data-testid=updates-available]"));

        cut.Find("[data-testid=updates-install]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=updates-install-started]")), Patience);
        Assert.Equal(1, _api.InstallUpdateCalls);
        Assert.Contains("restarts", cut.Find("[data-testid=updates-install-started]").TextContent, StringComparison.Ordinal);
        Assert.True(cut.Find("[data-testid=updates-install]").HasAttribute("disabled"));
    }

    [Fact]
    public void Install_now_is_not_offered_while_the_agent_is_up_to_date()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.NotNull(cut.Find("[data-testid=updates-check]"));
        Assert.Empty(cut.FindAll("[data-testid=updates-install]"));
    }

    [Fact]
    public void An_agent_that_refuses_the_update_shows_the_reason_next_to_install_now()
    {
        _api.UpdateStatus = new UpdateStatusResponse(true, "1.0.0", "2.0.0", UpdateAvailable: true, CheckedAt: DateTimeOffset.UtcNow);
        _api.InstallUpdateFailure = new ApiException(409, Samples.Problem(409, "update_refused", "The release has no installer."));
        IRenderedComponent<SettingsPage> cut = RenderPage();

        cut.Find("[data-testid=updates-install]").Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=updates-install-failed]")), Patience);
        Assert.Contains("no installer", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-testid=updates-install-started]"));
    }

    [Fact]
    public void The_privacy_card_explains_when_no_privacy_metrics_are_supported()
    {
        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.NotNull(cut.Find("[data-testid=privacy-card]"));
        Assert.NotNull(cut.Find("[data-testid=privacy-unsupported]"));
    }

    [Fact]
    public void The_privacy_card_toggles_save_enabled_and_expose_immediately_and_spring_back_on_error()
    {
        _api.Catalog = new MetricList(
        [
            .. _api.Catalog.Metrics,
            Samples.Metric("window.title", "Active window title", enabled: false) with { ExposeToHa = false, EnabledDefault = false, Context = "user" },
            Samples.Metric("window.process", "Active window process", enabled: false) with { ExposeToHa = false, EnabledDefault = false, Context = "user" },
            Samples.Metric("privacy.microphone_in_use", "Microphone in use", enabled: true) with { ExposeToHa = false, EnabledDefault = false, Context = "user" },
            Samples.Metric("privacy.webcam_in_use", "Webcam in use", enabled: false) with { ExposeToHa = false, EnabledDefault = false, Context = "user" },
        ]);

        IRenderedComponent<SettingsPage> cut = RenderPage();

        Assert.Equal("false", cut.Find("[data-testid='privacy-toggle-window.title']").GetAttribute("data-checked"));
        Assert.Equal("false", cut.Find("[data-testid='privacy-toggle-privacy.microphone_in_use']").GetAttribute("data-checked"));
        Assert.NotNull(cut.Find("[data-testid='privacy-local-only-privacy.microphone_in_use']"));

        cut.Find("[data-testid='privacy-toggle-window.title'] input").Change(true);

        cut.WaitForAssertion(() => Assert.Single(_api.Overrides), Patience);
        (string id, MetricOverride saved) = _api.Overrides[0];
        Assert.Equal("window.title", id);
        Assert.True(saved.Enabled);
        Assert.True(saved.ExposeToHa);
        Assert.Equal("true", cut.Find("[data-testid='privacy-toggle-window.title']").GetAttribute("data-checked"));

        _api.OverrideFailure = new ApiException(500, Samples.Problem(500, "internal_error", "Failed."));
        cut.Find("[data-testid='privacy-toggle-privacy.webcam_in_use'] input").Change(true);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=privacy-failed]")), Patience);
        Assert.Equal("false", cut.Find("[data-testid='privacy-toggle-privacy.webcam_in_use']").GetAttribute("data-checked"));
    }

    private IRenderedComponent<SettingsPage> RenderPage()
    {
        Render<MudPopoverProvider>();
        Render<MudDialogProvider>();
        IRenderedComponent<SettingsPage> cut = Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=settings-form], [data-testid=error-display]")), Patience);
        return cut;
    }
}
