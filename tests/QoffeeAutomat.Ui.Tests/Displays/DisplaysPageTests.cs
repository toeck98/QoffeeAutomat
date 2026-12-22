using System.Globalization;
using Bunit;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Controls;
using QoffeeAutomat.Ui.Components.Pages.Displays;
using QoffeeAutomat.Ui.Tests.Support;
using IElement = AngleSharp.Dom.IElement;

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

    [Fact]
    public void The_preview_of_the_real_setup_is_drawn_exactly_to_scale()
    {
        _api.CurrentDisplays = new DisplayTopologySnapshot([.. DeskLive], "deskmode_2screens", false, null, true);

        IRenderedComponent<DisplaysPage> cut = RenderPage();

        IElement tvBox = cut.Find("[data-testid=displays-current-preview] [data-testid=preview-monitor-8453]");
        IElement dellBox = cut.Find("[data-testid=displays-current-preview] [data-testid=preview-monitor-8449]");
        (double X, double Y, double Width, double Height) tv = RectOf(tvBox);
        (double X, double Y, double Width, double Height) dell = RectOf(dellBox);

        Assert.Equal("portrait", dellBox.GetAttribute("data-orientation"));
        Assert.Equal("1080", dellBox.GetAttribute("data-footprint-width"));
        Assert.Equal("1920", dellBox.GetAttribute("data-footprint-height"));
        Assert.Equal("landscape", tvBox.GetAttribute("data-orientation"));
        Assert.Equal("3840", tvBox.GetAttribute("data-footprint-width"));
        Assert.Equal("2160", tvBox.GetAttribute("data-footprint-height"));

        // One scale for both axes and both monitors.
        Near(1080.0 / 1920.0, dell.Width / dell.Height, 0.001);
        Near(3840.0 / 2160.0, tv.Width / tv.Height, 0.001);
        Near(1080.0 / 3840.0, dell.Width / tv.Width, 0.001);

        // The TV ends where the DELL begins (no gap that hides anything), and the DELL is lower by 116 of 2160 pixels of the TV.
        Near(tv.X + tv.Width, dell.X, 0.01);
        Near(116.0 / 2160.0, (dell.Y - tv.Y) / tv.Height, 0.001);

        // Touching monitors are neither an overlap nor a clone.
        Assert.Equal("false", tvBox.GetAttribute("data-overlap"));
        Assert.Equal("false", dellBox.GetAttribute("data-overlap"));
        Assert.Equal("false", tvBox.GetAttribute("data-cloned"));
        Assert.Equal("false", dellBox.GetAttribute("data-cloned"));

        // The canvas is as tall as the desktop is, within limits.
        (double _, double canvasHeight) = CanvasOf(cut.Find("[data-testid=displays-current-preview] svg"));
        Assert.InRange(canvasHeight, 160.0, 320.0);
        Assert.InRange(tv.X, 0.0, 600.0);
        Assert.InRange(dell.X + dell.Width, 0.0, 600.0);
        Assert.InRange(dell.Y + dell.Height, 0.0, canvasHeight);

        // The label of the turned monitor shows the upright size and the angle; the tooltip has the details and the saved size.
        Assert.Contains("1080×1920 · 270°", dellBox.QuerySelectorAll("text").Select(t => t.TextContent).ToList(), StringComparer.Ordinal);
        string tooltip = dellBox.QuerySelector("title")!.TextContent;
        Assert.Contains("DELL AW2518HF", tooltip, StringComparison.Ordinal);
        Assert.Contains("1080×1920", tooltip, StringComparison.Ordinal);
        Assert.Contains("1920×1080", tooltip, StringComparison.Ordinal);
        Assert.Contains("119.982", tooltip, StringComparison.Ordinal);
        Assert.Contains("125%", tooltip, StringComparison.Ordinal);
        Assert.Contains("270°", tooltip, StringComparison.Ordinal);
        Assert.Contains("X=3840, Y=116", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_monitor_turned_by_180_degrees_stays_landscape()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(Monitor(1, "Flipped", 0, 0, 1920, 1080, rotation: 180, primary: true));

        IElement box = cut.Find("[data-testid=preview-monitor-1]");
        Assert.Equal("landscape", box.GetAttribute("data-orientation"));
        Assert.Equal("1920", box.GetAttribute("data-footprint-width"));
        Assert.Equal("1080", box.GetAttribute("data-footprint-height"));
    }

    [Fact]
    public void Negative_positions_are_placed_relative_to_the_upper_left_corner_of_the_desktop()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Main", 0, 0, 2560, 1440, primary: true),
            Monitor(2, "Left", -1920, 0, 1920, 1080),
            Monitor(3, "Above", 0, -1080, 1920, 1080));

        (double X, double Y, double Width, double Height) main = RectOf(cut.Find("[data-testid=preview-monitor-1]"));
        (double X, double Y, double Width, double Height) left = RectOf(cut.Find("[data-testid=preview-monitor-2]"));
        (double X, double Y, double Width, double Height) above = RectOf(cut.Find("[data-testid=preview-monitor-3]"));

        Near(left.X + left.Width, main.X, 0.01);
        Near(left.Y, above.Y + above.Height, 0.01);
        Near(main.Y, above.Y + above.Height, 0.01);
        Near(1920.0 / 2560.0, left.Width / main.Width, 0.001);
        Near(1080.0 / 1440.0, left.Height / main.Height, 0.001);
        Assert.True(left.X >= 0.0);
        Assert.True(above.Y >= 0.0);
        Assert.Empty(cut.FindAll("g[data-overlap=true]"));
    }

    [Fact]
    public void Monitors_stacked_vertically_fit_the_canvas_in_proportion()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Top", 0, 0, 1920, 1080, primary: true),
            Monitor(2, "Bottom", 0, 1080, 1920, 1080));

        (double X, double Y, double Width, double Height) top = RectOf(cut.Find("[data-testid=preview-monitor-1]"));
        (double X, double Y, double Width, double Height) bottom = RectOf(cut.Find("[data-testid=preview-monitor-2]"));
        (double _, double canvasHeight) = CanvasOf(cut.Find("svg"));

        // A tall desktop makes the canvas taller than the 210 units of a wide one, up to the limit.
        Assert.Equal(320.0, canvasHeight);
        Near(top.Y + top.Height, bottom.Y, 0.01);
        Near(top.Width, bottom.Width, 0.01);
        Near(1920.0 / 1080.0, top.Width / top.Height, 0.001);
        Near(top.X, bottom.X, 0.01);
        Assert.InRange(top.Y, 0.0, canvasHeight);
        Assert.InRange(bottom.Y + bottom.Height, 0.0, canvasHeight);
    }

    [Fact]
    public void A_wide_desktop_gets_a_flat_canvas()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Left", 0, 0, 1920, 1080, primary: true),
            Monitor(2, "Right", 1920, 0, 1920, 1080),
            Monitor(3, "Far right", 3840, 0, 1920, 1080));

        (double _, double canvasHeight) = CanvasOf(cut.Find("svg"));

        Assert.Equal(160.0, canvasHeight);
    }

    [Fact]
    public void Monitors_that_cover_each_other_without_being_clones_are_marked_as_overlapping()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "A", 0, 0, 1920, 1080, primary: true),
            Monitor(2, "B", 960, 0, 1920, 1080),
            Monitor(3, "C", 4000, 0, 1920, 1080));

        IElement a = cut.Find("[data-testid=preview-monitor-1]");
        IElement b = cut.Find("[data-testid=preview-monitor-2]");
        IElement c = cut.Find("[data-testid=preview-monitor-3]");

        Assert.Equal("true", a.GetAttribute("data-overlap"));
        Assert.Equal("true", b.GetAttribute("data-overlap"));
        Assert.Equal("false", c.GetAttribute("data-overlap"));
        Assert.Contains("qa-display-overlap", a.QuerySelector("rect.qa-display-rect")!.ClassList);
        Assert.Contains("qa-display-overlap", b.QuerySelector("rect.qa-display-rect")!.ClassList);
        Assert.DoesNotContain("qa-display-overlap", c.QuerySelector("rect.qa-display-rect")!.ClassList);
        Assert.Equal("false", a.GetAttribute("data-cloned"));
        Assert.Contains("Overlaps another monitor", a.QuerySelector("title")!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Cloned_monitors_are_offset_so_that_they_stay_visible_and_are_not_an_overlap()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Main", 0, 0, 1920, 1080, primary: true, cloneGroup: 1),
            Monitor(2, "Copy", 0, 0, 1920, 1080, cloneGroup: 1),
            Monitor(3, "Other", 1920, 0, 1920, 1080));

        IElement main = cut.Find("[data-testid=preview-monitor-1]");
        IElement copy = cut.Find("[data-testid=preview-monitor-2]");
        IElement other = cut.Find("[data-testid=preview-monitor-3]");
        (double X, double Y, double Width, double Height) mainRect = RectOf(main);
        (double X, double Y, double Width, double Height) copyRect = RectOf(copy);

        Assert.Equal("true", main.GetAttribute("data-cloned"));
        Assert.Equal("true", copy.GetAttribute("data-cloned"));
        Assert.Equal("false", other.GetAttribute("data-cloned"));
        Assert.Equal("false", main.GetAttribute("data-overlap"));
        Assert.Equal("false", copy.GetAttribute("data-overlap"));
        Near(mainRect.X + 6.0, copyRect.X, 0.01);
        Near(mainRect.Y + 6.0, copyRect.Y, 0.01);
        Near(mainRect.Width, copyRect.Width, 0.01);
        Assert.Contains("⧉", copy.QuerySelector("text.qa-display-title")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("⧉", main.QuerySelector("text.qa-display-title")!.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("⧉", other.QuerySelector("text.qa-display-title")!.TextContent, StringComparison.Ordinal);

        // The offset stays inside the canvas.
        (double _, double canvasHeight) = CanvasOf(cut.Find("svg"));
        Assert.InRange(copyRect.X + copyRect.Width, 0.0, 600.0);
        Assert.InRange(copyRect.Y + copyRect.Height, 0.0, canvasHeight);
    }

    [Fact]
    public void Monitors_with_the_same_rectangle_count_as_clones_even_without_a_clone_group()
    {
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Main", 0, 0, 1920, 1080, primary: true),
            Monitor(2, "Copy", 0, 0, 1920, 1080));

        Assert.Equal("true", cut.Find("[data-testid=preview-monitor-1]").GetAttribute("data-cloned"));
        Assert.Equal("true", cut.Find("[data-testid=preview-monitor-2]").GetAttribute("data-cloned"));
        Assert.Equal("false", cut.Find("[data-testid=preview-monitor-1]").GetAttribute("data-overlap"));
        Assert.Equal("false", cut.Find("[data-testid=preview-monitor-2]").GetAttribute("data-overlap"));
    }

    [Fact]
    public void Every_box_has_its_own_clip_path_and_a_tooltip_even_with_several_previews_on_a_page()
    {
        IRenderedComponent<DisplayLayoutPreview> first = RenderPreview(
            Monitor(1, "Main", 0, 0, 3840, 2160, primary: true),
            Monitor(2, "Side", 3840, 0, 1920, 1080, rotation: 270));
        // The popover provider is already mounted by RenderPreview above (MudBlazor 9 allows only one per context).
        IRenderedComponent<DisplayLayoutPreview> second = Render<DisplayLayoutPreview>(parameters => parameters.Add(
            p => p.Monitors,
            [
                Monitor(1, "Main", 0, 0, 3840, 2160, primary: true),
                Monitor(2, "Side", 3840, 0, 1920, 1080, rotation: 270),
            ]));

        List<string> ids = [];
        foreach (IRenderedComponent<DisplayLayoutPreview> preview in new[] { first, second })
        {
            foreach (IElement box in preview.FindAll("g.qa-display-box"))
            {
                string id = box.QuerySelector("[id^=qa-clip-]")!.GetAttribute("id")!;
                Assert.Equal($"url(#{id})", box.QuerySelector("g[clip-path]")!.GetAttribute("clip-path"));
                Assert.NotEmpty(box.QuerySelector("title")!.TextContent);
                ids.Add(id);
            }
        }

        Assert.Equal(4, ids.Count);
        Assert.Equal(4, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Small_boxes_get_a_shorter_and_smaller_label()
    {
        // A 4K desktop with a narrow monitor next to it: the narrow box has less room than the wide one.
        IRenderedComponent<DisplayLayoutPreview> cut = RenderPreview(
            Monitor(1, "Wide", 0, 0, 3840, 2160, primary: true, hz: 120, dpi: 125, hdr: true),
            Monitor(2, "Narrow", 3840, 0, 1080, 1920, rotation: 270, hz: 60));

        string[] wide = [.. cut.Find("[data-testid=preview-monitor-1]").QuerySelectorAll("text").Select(t => t.TextContent)];
        string[] narrow = [.. cut.Find("[data-testid=preview-monitor-2]").QuerySelectorAll("text").Select(t => t.TextContent)];

        Assert.Equal(3, wide.Length);
        Assert.Equal("★ Wide", wide[0]);
        Assert.Equal("3840×2160", wide[1]);
        Assert.Equal("@ 120Hz · 125% · HDR", wide[2]);
        Assert.Equal("Narrow", narrow[0]);
        Assert.Equal("1080×1920 · 270°", narrow[1]);

        // The title of the narrow box is set smaller than that of the wide one.
        Assert.StartsWith("font-size:13", cut.Find("[data-testid=preview-monitor-1] text.qa-display-title").GetAttribute("style"), StringComparison.Ordinal);
        Assert.StartsWith("font-size:11", cut.Find("[data-testid=preview-monitor-2] text.qa-display-title").GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_preview_of_the_editor_follows_the_position_while_it_is_typed()
    {
        _api.DisplayProfiles.Add(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "deskmode_2screens", "Desk", DeskMode, Enabled: true, ExposeToHa: true, Revision: 1));
        IRenderedComponent<DisplaysPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-display-deskmode_2screens]").Click();
        dialogs.WaitForElement("[data-testid=monitor-x-1]");
        (double X, double Y, double Width, double Height) before = RectOf(dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8449]"));

        // The DELL moves 960 pixels to the right: a gap opens between the two monitors.
        NumericInput(dialogs, "monitor-x-1").Input("4800");

        dialogs.WaitForAssertion(() =>
        {
            (double X, double Y, double Width, double Height) after = RectOf(dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8449]"));
            (double X, double Y, double Width, double Height) tv = RectOf(dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8453]"));
            Assert.True(after.X > tv.X + tv.Width, "The DELL is no longer next to the TV.");
            Assert.NotEqual(before.X, after.X);

            // 4800 pixels of a 3840 pixel wide TV.
            Near(4800.0 / 3840.0, (after.X - tv.X) / tv.Width, 0.002);
        });

        NumericInput(dialogs, "monitor-y-1").Input("500");

        dialogs.WaitForAssertion(() =>
        {
            (double X, double Y, double Width, double Height) after = RectOf(dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8449]"));
            (double X, double Y, double Width, double Height) tv = RectOf(dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8453]"));
            Near(500.0 / 2160.0, (after.Y - tv.Y) / tv.Height, 0.002);
        });
    }

    [Fact]
    public void The_preview_of_the_editor_follows_the_size_while_it_is_typed()
    {
        _api.DisplayProfiles.Add(new DisplayProfileDocument(DocumentSchema.CurrentVersion, "deskmode_2screens", "Desk", DeskMode, Enabled: true, ExposeToHa: true, Revision: 1));
        IRenderedComponent<DisplaysPage> cut = RenderPage(out IRenderedComponent<MudDialogProvider> dialogs);

        cut.Find("[data-testid=edit-display-deskmode_2screens]").Click();
        dialogs.WaitForElement("[data-testid=monitor-width-0]");
        Assert.Equal("3840", dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8453]").GetAttribute("data-footprint-width"));

        NumericInput(dialogs, "monitor-width-0").Input("2560");
        NumericInput(dialogs, "monitor-height-0").Input("1440");

        dialogs.WaitForAssertion(() =>
        {
            IElement tv = dialogs.Find("[data-testid=display-editor-preview] [data-testid=preview-monitor-8453]");
            Assert.Equal("2560", tv.GetAttribute("data-footprint-width"));
            Assert.Equal("1440", tv.GetAttribute("data-footprint-height"));
        });
    }

    private static IElement NumericInput(IRenderedComponent<MudDialogProvider> dialogs, string testId)
    {
        IElement element = dialogs.Find($"[data-testid={testId}]");
        return string.Equals(element.TagName, "input", StringComparison.OrdinalIgnoreCase) ? element : dialogs.Find($"[data-testid={testId}] input");
    }

    private IRenderedComponent<DisplayLayoutPreview> RenderPreview(params DisplayMonitorConfig[] monitors)
    {
        Render<MudPopoverProvider>();
        return Render<DisplayLayoutPreview>(parameters => parameters.Add(p => p.Monitors, monitors));
    }

    private static DisplayMonitorConfig Monitor(
        uint id,
        string name,
        int x,
        int y,
        int width,
        int height,
        int rotation = 0,
        bool primary = false,
        int? cloneGroup = null,
        double hz = 60,
        int? dpi = null,
        bool hdr = false)
    {
        return new DisplayMonitorConfig(
            $@"\\?\DISPLAY#TEST{id}#1",
            name,
            id,
            0,
            0,
            true,
            primary,
            x,
            y,
            width,
            height,
            hz,
            rotation,
            dpi,
            hdr ? true : null,
            cloneGroup);
    }

    /// <summary>The drawn rectangle of a monitor box (not its clip path).</summary>
    private static (double X, double Y, double Width, double Height) RectOf(IElement box)
    {
        IElement rect = box.QuerySelector("rect.qa-display-rect")!;
        return (Number(rect, "x"), Number(rect, "y"), Number(rect, "width"), Number(rect, "height"));
    }

    private static (double Width, double Height) CanvasOf(IElement svg)
    {
        string[] viewBox = svg.GetAttribute("viewBox")!.Split(' ');
        return (double.Parse(viewBox[2], CultureInfo.InvariantCulture), double.Parse(viewBox[3], CultureInfo.InvariantCulture));
    }

    private static void Near(double expected, double actual, double tolerance)
    {
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"Expected {expected} ± {tolerance}, but it was {actual}.");
    }

    private static double Number(IElement element, string attribute)
    {
        return double.Parse(element.GetAttribute(attribute)!, CultureInfo.InvariantCulture);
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
