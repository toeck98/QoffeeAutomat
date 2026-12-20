using Bunit;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Ui.Components.Controls;
using QoffeeAutomat.Ui.Components.Services;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Shell;

/// <summary>The theme: System (default), Light and Dark, remembered in the browser, and the live reaction to the OS setting (T722).</summary>
[Trait("Category", "Ui")]
public sealed class ThemeTests : BunitContext, IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly FakeBrowserInterop _browser = new();

    public ThemeTests()
    {
        UiTestSetup.Register(this, new FakeAgentApi().SignedIn(), _browser);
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
        Assert.Null(Theme.DataTheme);
    }

    [Theory]
    [InlineData(ThemePreference.Light, false, "light")]
    [InlineData(ThemePreference.Light, true, "light")]
    [InlineData(ThemePreference.Dark, false, "dark")]
    [InlineData(ThemePreference.Dark, true, "dark")]
    public void An_explicit_choice_ignores_the_operating_system(ThemePreference preference, bool systemIsDark, string dataTheme)
    {
        Theme.SetPreference(preference);
        Theme.SetSystemDarkMode(systemIsDark);

        Assert.Equal(preference == ThemePreference.Dark, Theme.IsDarkMode);
        Assert.Equal(dataTheme, Theme.DataTheme);
    }

    [Fact]
    public void Only_a_change_of_the_effective_theme_is_announced()
    {
        int changes = 0;
        Theme.Changed += (_, _) => changes++;

        Theme.SetPreference(ThemePreference.Light);
        Theme.SetSystemDarkMode(true); // not visible: Light wins
        Theme.SetPreference(ThemePreference.Light); // no change

        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData(null, ThemePreference.System)]
    [InlineData("", ThemePreference.System)]
    [InlineData("system", ThemePreference.System)]
    [InlineData("nonsense", ThemePreference.System)]
    [InlineData("light", ThemePreference.Light)]
    [InlineData("DARK", ThemePreference.Dark)]
    public void A_stored_value_is_read_defensively(string? stored, ThemePreference expected)
    {
        Assert.Equal(expected, ThemeState.ParseStorageValue(stored));
    }

    [Fact]
    public void The_switch_offers_System_Light_and_Dark_and_marks_the_active_one()
    {
        IRenderedComponent<ThemeSwitch> cut = Render<ThemeSwitch>();

        Assert.Equal(["system", "light", "dark"], cut.FindAll("[data-theme-option]").Select(button => button.GetAttribute("data-theme-option") ?? string.Empty).ToArray());
        Assert.Equal("true", cut.Find("[data-theme-option=system]").GetAttribute("aria-pressed"));
        Assert.Equal("false", cut.Find("[data-theme-option=dark]").GetAttribute("aria-pressed"));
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
        Assert.Equal("true", cut.Find($"[data-theme-option={option}]").GetAttribute("aria-pressed"));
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

    [Fact]
    public void Without_a_stored_choice_the_app_starts_in_System_mode()
    {
        IRenderedComponent<ThemeHost> cut = Render<ThemeHost>();

        // The first render has applied the theme once: nothing to override, so the attribute is removed (or stays absent).
        cut.WaitForAssertion(() => Assert.NotEmpty(_browser.AppliedThemes), Patience);
        Assert.Equal(ThemePreference.System, Theme.Preference);
        Assert.DoesNotContain(_browser.AppliedThemes, value => value is not null);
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
    public void The_whole_app_starts_with_the_stored_theme_and_keeps_the_switch_out_of_the_app_bar()
    {
        _browser.Storage[ThemeSwitch.StorageKey] = "dark";

        IRenderedComponent<QoffeeAutomat.Ui.Components.App> cut = Render<QoffeeAutomat.Ui.Components.App>();

        cut.WaitForAssertion(() => Assert.True(Theme.IsDarkMode), Patience);
        Assert.Contains("dark", _browser.AppliedThemes);
        Assert.Empty(cut.FindAll(".mud-appbar [data-theme-option]"));
    }

    [Fact]
    public void The_signed_in_layout_does_not_render_the_switch_in_the_app_bar()
    {
        IRenderedComponent<QoffeeAutomat.Ui.Components.Layout.MainLayout> cut = Render<QoffeeAutomat.Ui.Components.Layout.MainLayout>();

        Assert.NotEmpty(cut.FindAll(".mud-appbar"));
        Assert.Empty(cut.FindAll("[data-theme-option]"));
    }

    [Theory]
    [InlineData("dark", ThemePreference.Dark)]
    [InlineData("light", ThemePreference.Light)]
    [InlineData("system", ThemePreference.System)]
    public void The_settings_page_offers_the_switch_and_switches_the_theme(string option, ThemePreference expected)
    {
        RenderStartedHost();

        IRenderedComponent<QoffeeAutomat.Ui.Components.Pages.Settings.SettingsPage> cut = Render<QoffeeAutomat.Ui.Components.Pages.Settings.SettingsPage>();

        Assert.Equal(3, cut.FindAll("[data-testid=appearance-card] [data-theme-option]").Count);
        cut.Find($"[data-testid=appearance-card] [data-theme-option={option}]").Click();

        Assert.Equal(expected, Theme.Preference);
        Assert.Equal(option, _browser.Storage[ThemeSwitch.StorageKey]);
        Assert.Equal("true", cut.Find($"[data-theme-option={option}]").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void A_change_of_the_operating_system_setting_is_followed_in_System_mode_only()
    {
        RenderStartedHost();

        // System mode: the OS decides, live.
        Theme.SetSystemDarkMode(true);
        Assert.True(Theme.IsDarkMode);
        Theme.SetSystemDarkMode(false);
        Assert.False(Theme.IsDarkMode);

        // Light: the OS is ignored.
        Theme.SetPreference(ThemePreference.Light);
        Theme.SetSystemDarkMode(true);
        Assert.False(Theme.IsDarkMode);

        // Dark and then the OS turns light: still dark.
        Theme.SetPreference(ThemePreference.Dark);
        Theme.SetSystemDarkMode(false);
        Assert.True(Theme.IsDarkMode);

        // Back to System: the last OS setting (light) applies again.
        Theme.SetPreference(ThemePreference.System);
        Assert.False(Theme.IsDarkMode);
    }
}
