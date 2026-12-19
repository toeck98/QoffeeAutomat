using Bunit;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Hub.Api;
using QoffeeAutomat.Hub.Ui.Services;
using QoffeeAutomat.Hub.Ui.Tests.Support;
using QoffeeAutomat.Ui.Components.Controls;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Hub.Ui.Tests.Shell;

/// <summary>The theme of the hub UI: System (default), Light and Dark, remembered in the browser, and the live reaction to the OS setting (T722).</summary>
[Trait("Category", "HubUi")]
public sealed class ThemeTests : BunitContext, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeHubApi _hub = new();
    private readonly FakeBrowserInterop _browser = new();

    public ThemeTests()
    {
        HubUiTestSetup.Register(this, _hub, _browser);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // MudBlazor's PointerEventsNoneService is only IAsyncDisposable, so the context must be disposed asynchronously.
    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    private ThemeState Theme => Services.GetRequiredService<ThemeState>();

    /// <summary>Renders the theme host and waits until its first render has read the store and applied the theme.</summary>
    private IRenderedComponent<ThemeHost> RenderStartedHost()
    {
        IRenderedComponent<ThemeHost> host = Render<ThemeHost>();
        host.WaitForAssertion(() => Assert.NotEmpty(_browser.AppliedThemes), Patience);
        return host;
    }

    [Fact]
    public void The_default_is_System_and_follows_the_operating_system()
    {
        Assert.Equal(ThemePreference.System, Theme.Preference);
        Assert.Null(Theme.DataTheme);
        Assert.False(Theme.IsDarkMode);

        Theme.SetSystemDarkMode(true);

        Assert.True(Theme.IsDarkMode);
    }

    [Theory]
    [InlineData("dark", ThemePreference.Dark)]
    [InlineData("light", ThemePreference.Light)]
    public void Picking_a_theme_applies_and_remembers_it(string option, ThemePreference expected)
    {
        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();
        RenderStartedHost();

        cut.Find($"[data-theme-option={option}]").Click();

        Assert.Equal(expected, Theme.Preference);
        Assert.Equal(option, _browser.Storage[ThemeSwitch.StorageKey]);
        cut.WaitForAssertion(() => Assert.Equal(option, _browser.AppliedThemes[^1]), Patience);
    }

    [Fact]
    public void Going_back_to_System_removes_the_override_from_the_page()
    {
        RenderStartedHost();
        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();
        cut.Find("[data-theme-option=dark]").Click();

        cut.Find("[data-theme-option=system]").Click();

        Assert.Equal("system", _browser.Storage[ThemeSwitch.StorageKey]);
        cut.WaitForAssertion(() => Assert.Null(_browser.AppliedThemes[^1]), Patience);
    }

    [Theory]
    [InlineData("dark", ThemePreference.Dark, true)]
    [InlineData("light", ThemePreference.Light, false)]
    public void A_stored_choice_is_applied_when_the_app_starts(string stored, ThemePreference expected, bool dark)
    {
        _browser.Storage[ThemeSwitch.StorageKey] = stored;

        IRenderedComponent<ThemeHost> cut = Render<ThemeHost>();

        cut.WaitForAssertion(() => Assert.Equal(stored, _browser.AppliedThemes.LastOrDefault()), Patience);
        Assert.Equal(expected, Theme.Preference);
        Assert.Equal(dark, Theme.IsDarkMode);
    }

    [Fact]
    public void The_whole_hub_app_starts_with_the_stored_theme_and_offers_the_switch()
    {
        _hub.SignedIn(HubRoleNames.Admin);
        _browser.Storage[ThemeSwitch.StorageKey] = "dark";

        IRenderedComponent<QoffeeAutomat.Hub.Ui.App> cut = Render<QoffeeAutomat.Hub.Ui.App>();

        cut.WaitForAssertion(() => Assert.True(Theme.IsDarkMode), Patience);
        Assert.Contains("dark", _browser.AppliedThemes);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-theme-option]")), Patience);
    }

    [Fact]
    public void A_change_of_the_operating_system_setting_is_followed_in_System_mode_only()
    {
        RenderStartedHost();

        Theme.SetSystemDarkMode(true);
        Assert.True(Theme.IsDarkMode);
        Theme.SetSystemDarkMode(false);
        Assert.False(Theme.IsDarkMode);

        Theme.SetPreference(ThemePreference.Light);
        Theme.SetSystemDarkMode(true);
        Assert.False(Theme.IsDarkMode);

        Theme.SetPreference(ThemePreference.Dark);
        Theme.SetSystemDarkMode(false);
        Assert.True(Theme.IsDarkMode);

        Theme.SetPreference(ThemePreference.System);
        Assert.False(Theme.IsDarkMode);
    }
}
