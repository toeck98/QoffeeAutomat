using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Ui.Components.Controls;
using QoffeeAutomat.Ui.Components.Pages.Apps;
using QoffeeAutomat.Ui.Components.Services;
using QoffeeAutomat.Ui.Tests.Support;

namespace QoffeeAutomat.Ui.Tests.Controls;

/// <summary>bUnit tests for <see cref="IconPicker"/> and its use in the app editor (T724).</summary>
[Trait("Category", "IconPicker")]
public sealed class IconPickerTests : BunitContext, IAsyncLifetime
{
    private readonly FakeAgentApi _api = new FakeAgentApi().SignedIn();
    private readonly FakeBrowserInterop _browser = new();
    private readonly List<string> _changes = [];

    public IconPickerTests()
    {
        UiTestSetup.Register(this, _api, _browser);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new Task DisposeAsync() => base.DisposeAsync().AsTask();

    [Fact]
    public void Renders_the_current_value_and_keeps_the_panel_closed()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker("mdi:play");

        Assert.Equal("mdi:play", cut.Find("[data-testid=field-icon] input").GetAttribute("value"));
        Assert.Equal("mdi:play", cut.Find("[data-testid=icon-preview]").GetAttribute("data-icon"));
        Assert.Empty(cut.FindAll("[data-testid=icon-panel]"));
        Assert.Empty(cut.FindAll("[data-testid=icon-suggest]"));
    }

    [Fact]
    public void Opening_the_panel_shows_the_whole_catalog_and_the_categories()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);

        cut.Find("[data-testid=icon-toggle]").Click();

        Assert.NotNull(cut.Find("[data-testid=icon-panel]"));
        Assert.NotNull(cut.Find("[data-testid=icon-none]"));
        Assert.NotNull(cut.Find("[data-testid=icon-category-all]"));
        foreach (string category in MdiIconCatalog.Categories)
        {
            Assert.NotNull(cut.Find($"[data-testid=icon-category-{category}]"));
        }

        Assert.Equal(MdiIconCatalog.All.Count, cut.FindAll("[data-testid^='icon-mdi:']").Count);
        Assert.Equal("mdi:play", cut.Find("[data-testid='icon-mdi:play']").GetAttribute("title"));
    }

    [Fact]
    public void Search_finds_icons_by_german_and_english_words()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);
        cut.Find("[data-testid=icon-toggle]").Click();

        cut.Find("[data-testid=icon-search] input").Input("lautstärke");

        Assert.NotEmpty(cut.FindAll("[data-testid='icon-mdi:volume-high']"));
        Assert.Empty(cut.FindAll("[data-testid='icon-mdi:gamepad-variant']"));

        cut.Find("[data-testid=icon-search] input").Input("game");

        Assert.NotEmpty(cut.FindAll("[data-testid='icon-mdi:gamepad-variant']"));
        Assert.Empty(cut.FindAll("[data-testid='icon-mdi:volume-high']"));
    }

    [Fact]
    public void Search_without_a_match_says_so_and_keeps_the_clear_button()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);
        cut.Find("[data-testid=icon-toggle]").Click();

        cut.Find("[data-testid=icon-search] input").Input("qqqzzzxxx");

        Assert.NotNull(cut.Find("[data-testid=icon-empty]"));
        Assert.Empty(cut.FindAll("[data-testid^='icon-mdi:']"));
        Assert.NotNull(cut.Find("[data-testid=icon-none]"));
    }

    [Fact]
    public void A_category_chip_filters_the_grid()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);
        cut.Find("[data-testid=icon-toggle]").Click();

        cut.Find("[data-testid=icon-category-Power]").Click();

        int expected = MdiIconCatalog.Search(null, "Power").Count;
        Assert.Equal(expected, cut.FindAll("[data-testid^='icon-mdi:']").Count);
        Assert.NotEmpty(cut.FindAll("[data-testid='icon-mdi:restart']"));
        Assert.Empty(cut.FindAll("[data-testid='icon-mdi:play']"));

        cut.Find("[data-testid=icon-category-all]").Click();

        Assert.Equal(MdiIconCatalog.All.Count, cut.FindAll("[data-testid^='icon-mdi:']").Count);
    }

    [Fact]
    public void Picking_an_icon_reports_it_and_closes_the_panel()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);
        cut.Find("[data-testid=icon-toggle]").Click();

        cut.Find("[data-testid='icon-mdi:restart']").Click();

        Assert.Equal("mdi:restart", Assert.Single(_changes));
        Assert.Empty(cut.FindAll("[data-testid=icon-panel]"));
    }

    [Fact]
    public void The_none_button_clears_the_icon()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker("mdi:power");
        cut.Find("[data-testid=icon-toggle]").Click();

        cut.Find("[data-testid=icon-none]").Click();

        Assert.Equal(string.Empty, Assert.Single(_changes));
    }

    [Fact]
    public void Free_text_accepts_any_icon_name_even_when_it_is_not_in_the_catalog()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null);

        cut.Find("[data-testid=field-icon] input").Input("phu:custom-device");

        Assert.Equal("phu:custom-device", Assert.Single(_changes));
    }

    [Fact]
    public void An_unknown_icon_name_still_gets_a_preview()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker("si:unknown");

        Assert.NotNull(cut.Find("[data-testid=icon-preview] svg"));
    }

    [Fact]
    public void A_suggestion_is_offered_while_it_differs_from_the_value_and_picks_on_click()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker("mdi:application", suggested: "mdi:spotify");

        IElement chip = cut.Find("[data-testid=icon-suggest]");
        Assert.Contains("mdi:spotify", chip.TextContent, StringComparison.Ordinal);
        chip.Click();

        Assert.Equal("mdi:spotify", Assert.Single(_changes));

        cut.Render(parameters => parameters.Add(picker => picker.Value, "mdi:spotify"));
        Assert.Empty(cut.FindAll("[data-testid=icon-suggest]"));
    }

    [Fact]
    public void The_test_id_prefix_is_applied_to_every_test_id()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker(null, prefix: "mode");
        cut.Find("[data-testid=mode-icon-toggle]").Click();

        Assert.NotNull(cut.Find("[data-testid=mode-icon-picker]"));
        Assert.NotNull(cut.Find("[data-testid=mode-field-icon] input"));
        Assert.NotNull(cut.Find("[data-testid=mode-icon-none]"));
        Assert.NotNull(cut.Find("[data-testid='mode-icon-mdi:play']"));
    }

    [Fact]
    public void A_disabled_picker_cannot_be_opened_or_edited()
    {
        IRenderedComponent<IconPicker> cut = RenderPicker("mdi:play", disabled: true);

        Assert.True(cut.Find("[data-testid=icon-toggle]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=field-icon] input").HasAttribute("disabled"));
    }

    [Fact]
    public void The_app_editor_suggests_an_icon_from_the_name_and_the_executable()
    {
        Render<MudPopoverProvider>();
        IRenderedComponent<MudDialogProvider> dialogs = Render<MudDialogProvider>();
        IRenderedComponent<AppsPage> page = Render<AppsPage>();

        page.Find("[data-testid=app-new]").Click();
        dialogs.WaitForElement("[data-testid=app-field-name]");

        // Nothing is suggested for an unknown app.
        dialogs.Find("[data-testid=app-field-name]").Input("My tool");
        Assert.Empty(dialogs.FindAll("[data-testid=app-icon-suggest]"));

        dialogs.Find("[data-testid=app-field-name]").Input("Spotify");
        dialogs.Find("[data-testid=app-field-executable]").Input(@"C:\Apps\Spotify\Spotify.exe");

        IElement chip = dialogs.Find("[data-testid=app-icon-suggest]");
        Assert.Contains("mdi:spotify", chip.TextContent, StringComparison.Ordinal);

        chip.Click();

        Assert.Equal("mdi:spotify", dialogs.Find("[data-testid=app-field-icon] input").GetAttribute("value"));
        Assert.Empty(dialogs.FindAll("[data-testid=app-icon-suggest]"));
    }

    private IRenderedComponent<IconPicker> RenderPicker(string? value, string? suggested = null, string? prefix = null, bool disabled = false)
    {
        Render<MudPopoverProvider>();
        return Render<IconPicker>(parameters => parameters
            .Add(picker => picker.Value, value)
            .Add(picker => picker.ValueChanged, EventCallback.Factory.Create<string>(this, change => _changes.Add(change)))
            .Add(picker => picker.SuggestedIcon, suggested)
            .Add(picker => picker.TestIdPrefix, prefix)
            .Add(picker => picker.Disabled, disabled));
    }
}
