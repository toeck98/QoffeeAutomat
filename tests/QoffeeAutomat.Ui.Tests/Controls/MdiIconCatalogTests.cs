using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Tests.Controls;

/// <summary>Tests of the offline icon catalog behind the icon picker (T724, D-015).</summary>
[Trait("Category", "IconPicker")]
public sealed class MdiIconCatalogTests
{
    [Fact]
    public void The_catalog_is_rich_and_has_no_duplicate_names()
    {
        Assert.InRange(MdiIconCatalog.All.Count, 120, 300);

        var names = MdiIconCatalog.All.Select(entry => entry.MdiName).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_entry_is_complete_and_in_a_known_category()
    {
        foreach (MdiIconEntry entry in MdiIconCatalog.All)
        {
            Assert.StartsWith("mdi:", entry.MdiName, StringComparison.Ordinal);
            Assert.Contains(entry.Category, MdiIconCatalog.Categories);
            Assert.False(string.IsNullOrWhiteSpace(entry.PreviewIcon), entry.MdiName);
            Assert.False(string.IsNullOrWhiteSpace(entry.Keywords), entry.MdiName);
        }
    }

    [Fact]
    public void Every_category_has_icons()
    {
        foreach (string category in MdiIconCatalog.Categories)
        {
            Assert.NotEmpty(MdiIconCatalog.Search(null, category));
        }
    }

    [Theory]
    [InlineData("lautstärke", "mdi:volume-high")]
    [InlineData("volume", "mdi:volume-high")]
    [InlineData("MUSIK", "mdi:music")]
    [InlineData("music", "mdi:music")]
    [InlineData("spiel", "mdi:gamepad-variant")]
    [InlineData("game", "mdi:gamepad-variant")]
    [InlineData("ausschalten", "mdi:power")]
    [InlineData("shutdown", "mdi:power")]
    [InlineData("browser", "mdi:web")]
    [InlineData("internet", "mdi:web")]
    [InlineData("mdi:monitor", "mdi:monitor")]
    public void Search_finds_icons_by_german_and_english_keywords_and_by_name(string query, string expected)
    {
        IReadOnlyList<MdiIconEntry> result = MdiIconCatalog.Search(query, null);

        Assert.Contains(result, entry => entry.MdiName == expected);
    }

    [Fact]
    public void Search_requires_every_word_to_match()
    {
        IReadOnlyList<MdiIconEntry> result = MdiIconCatalog.Search("musik lautstärke", null);

        Assert.Contains(result, entry => entry.MdiName == "mdi:volume-high");
        Assert.DoesNotContain(result, entry => entry.MdiName == "mdi:gamepad-variant");
    }

    [Fact]
    public void Search_with_nothing_returns_everything_and_nonsense_returns_nothing()
    {
        Assert.Equal(MdiIconCatalog.All.Count, MdiIconCatalog.Search(null, null).Count);
        Assert.Equal(MdiIconCatalog.All.Count, MdiIconCatalog.Search("  ", string.Empty).Count);
        Assert.Empty(MdiIconCatalog.Search("qqqzzzxxx", null));
    }

    [Fact]
    public void Search_restricts_to_a_category_case_insensitively()
    {
        IReadOnlyList<MdiIconEntry> audio = MdiIconCatalog.Search(null, "audio");

        Assert.NotEmpty(audio);
        Assert.All(audio, entry => Assert.Equal("Audio", entry.Category));

        IReadOnlyList<MdiIconEntry> volumeInGaming = MdiIconCatalog.Search("volume", "Gaming");
        Assert.Empty(volumeInGaming);
    }

    [Fact]
    public void Find_and_PreviewOf_handle_unknown_and_empty_names()
    {
        Assert.NotNull(MdiIconCatalog.Find(" mdi:play "));
        Assert.Null(MdiIconCatalog.Find("phu:custom-icon"));
        Assert.Null(MdiIconCatalog.Find(null));
        Assert.Equal(MdiIconCatalog.FallbackPreview, MdiIconCatalog.PreviewOf("si:whatever"));
        Assert.Equal(MdiIconCatalog.Find("mdi:play")!.PreviewIcon, MdiIconCatalog.PreviewOf("mdi:play"));
    }

    [Theory]
    [InlineData("Spotify", @"C:\Users\me\AppData\Roaming\Spotify\Spotify.exe", "mdi:spotify")]
    [InlineData("Discord", null, "mdi:discord")]
    [InlineData("Games", @"C:\Program Files (x86)\Steam\steam.exe", "mdi:steam")]
    [InlineData("Browser", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "mdi:google-chrome")]
    [InlineData("Firefox", "firefox.exe", "mdi:firefox")]
    [InlineData("Internet", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "mdi:microsoft-edge")]
    [InlineData("Recorder", @"C:\obs\bin\obs64.exe", "mdi:record-rec")]
    [InlineData("OBS", null, "mdi:record-rec")]
    [InlineData("Editor", @"C:\Users\me\AppData\Local\Programs\Microsoft VS Code\Code.exe", "mdi:microsoft-visual-studio-code")]
    [InlineData("Player", "/usr/bin/vlc", "mdi:vlc")]
    [InlineData("Slack", null, "mdi:slack")]
    [InlineData("Microsoft Teams", null, "mdi:microsoft-teams")]
    [InlineData("Meetings", "Zoom.exe", "mdi:video")]
    [InlineData("Telegram Desktop", null, "mdi:telegram")]
    [InlineData("WhatsApp", null, "mdi:whatsapp")]
    [InlineData("Mail", @"C:\Office\OUTLOOK.EXE", "mdi:microsoft-outlook")]
    [InlineData("Thunderbird", null, "mdi:email")]
    [InlineData("Notes", @"C:\Windows\System32\notepad.exe", "mdi:note-text")]
    [InlineData("Shell", "powershell.exe", "mdi:console")]
    [InlineData("Terminal", "wt.exe", "mdi:console")]
    [InlineData("Files", @"C:\Windows\explorer.exe", "mdi:folder")]
    [InlineData("Minecraft Launcher", null, "mdi:minecraft")]
    [InlineData("Blender", null, "mdi:cube-outline")]
    [InlineData("Calculator", "calc.exe", "mdi:calculator")]
    public void SuggestForApp_knows_common_applications(string name, string? executable, string expected)
    {
        Assert.Equal(expected, MdiIconCatalog.SuggestForApp(name, executable));
    }

    [Fact]
    public void Every_suggestion_is_an_icon_of_the_catalog()
    {
        string[] samples = ["spotify", "discord", "steam", "chrome", "firefox", "msedge", "brave", "obs64", "vscode", "vlc", "slack", "teams", "zoom", "telegram", "whatsapp", "outlook", "thunderbird", "notepad", "powershell", "explorer", "minecraft", "blender", "calc"];

        foreach (string sample in samples)
        {
            string? suggestion = MdiIconCatalog.SuggestForApp(sample, null);
            Assert.NotNull(suggestion);
            Assert.NotNull(MdiIconCatalog.Find(suggestion));
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("My Tool", @"C:\Tools\mytool.exe")]
    [InlineData("Barcode", "decoder.exe")]
    public void SuggestForApp_returns_null_for_unknown_applications(string? name, string? executable)
    {
        Assert.Null(MdiIconCatalog.SuggestForApp(name, executable));
    }
}
