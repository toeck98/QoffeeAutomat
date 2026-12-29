using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Core.GHelper;

namespace QoffeeAutomat.Core.Tests.GHelper;

/// <summary>The paths, the configuration file and the keys of G-Helper (D-058, T728).</summary>
[Trait("Category", "GHelper")]
public sealed class GHelperConfigTests
{
    [Theory]
    [InlineData(@"C:\Tools\GHelper\GHelper.exe", true)]
    [InlineData(@"d:\ghelper.EXE", true)]
    [InlineData(@"C:\Program Files\G-Helper\GHelper.exe", true)]
    [InlineData(@"C:\Tools\Other.exe", false)]
    [InlineData(@"C:\Tools\NotGHelper.exe", false)]
    [InlineData(@"GHelper.exe", false)]
    [InlineData(@"\\server\share\GHelper.exe", false)]
    [InlineData(@"\\?\C:\Tools\GHelper.exe", false)]
    [InlineData(@"C:\Tools\..\Windows\GHelper.exe", false)]
    [InlineData(@"C:/Tools/GHelper.exe", false)]
    [InlineData(@"C:\Tools\GHelper.exe /run", false)]
    [InlineData(@"""C:\Tools\GHelper.exe""", false)]
    [InlineData(@"C:\Tools\file.txt:GHelper.exe", false)]
    [InlineData(@"C:\Tools\\GHelper.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_plain_local_path_of_GHelper_exe_is_accepted(string? path, bool expected)
    {
        Assert.Equal(expected, GHelperPaths.IsValidExePath(path));
    }

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Roaming\GHelper\config.json", true)]
    [InlineData(@"C:\Users\me\settings.JSON", true)]
    [InlineData(@"C:\Users\me\config.txt", false)]
    [InlineData(@"C:\Users\me\.json", false)]
    [InlineData(@"C:\Users\..\config.json", false)]
    [InlineData(@"\\server\share\config.json", false)]
    [InlineData(null, false)]
    public void Only_a_plain_local_json_file_is_accepted_as_the_configuration(string? path, bool expected)
    {
        Assert.Equal(expected, GHelperPaths.IsValidConfigPath(path));
    }

    [Fact]
    public void Merge_keeps_unknown_members_and_their_exact_values()
    {
        IReadOnlyDictionary<string, JsonElement> current = GHelperConfigFile.Parse(Encoding.UTF8.GetBytes(
            """{ "charge_limit": 100, "ratio": 1.50, "ui_mode": "dark", "nested": { "a": [1, 2] }, "old": 1 }"""));

        byte[] merged = GHelperConfigFile.Merge(current, Json("""{ "charge_limit": 80, "old": null, "missing": null, "new_key": "x" }"""));

        IReadOnlyDictionary<string, JsonElement> result = GHelperConfigFile.Parse(merged);
        Assert.Equal(["charge_limit", "ratio", "ui_mode", "nested", "new_key"], result.Keys);
        Assert.Equal(80, result["charge_limit"].GetInt32());
        Assert.Equal("1.50", result["ratio"].GetRawText());
        Assert.Equal(2, result["nested"].GetProperty("a").GetArrayLength());
        Assert.Equal("x", result["new_key"].GetString());
    }

    [Fact]
    public void Parse_accepts_a_byte_order_mark_and_refuses_anything_but_an_object()
    {
        Assert.Single(GHelperConfigFile.Parse([0xEF, 0xBB, 0xBF, .. "{\"a\":1}"u8]));
        Assert.ThrowsAny<JsonException>(() => GHelperConfigFile.Parse("[1]"u8));
        Assert.ThrowsAny<JsonException>(() => GHelperConfigFile.Parse("{ broken"u8));
    }

    [Fact]
    public void Form_fields_write_every_key_that_G_Helper_needs()
    {
        IReadOnlyDictionary<string, JsonElement> changes = GHelperConfigMapper.ToChanges(new GHelperProfileSettings(
            PerformanceMode: 1,
            GpuMode: GHelperGpuModes.Eco,
            ChargeLimitPercent: 80,
            RefreshRateHz: 120,
            PowerLimits: new GHelperPowerLimits(90, SlowWatts: 100),
            KeyboardBrightness: 2,
            KeyboardMode: 1,
            KeyboardColor: "#FF8000",
            KeyboardSpeed: 0));

        Assert.All(["performance_mode", "performance_0", "performance_1", "performance_2"], key => Assert.Equal(1, changes[key].GetInt32()));
        Assert.Equal((0, 0, 1), (Number(changes, "gpu_mode"), Number(changes, "gpu_auto"), Number(changes, "gpu_mode_force_set")));
        Assert.Equal(80, Number(changes, "charge_limit"));
        Assert.Equal((1, 120, 120), (Number(changes, "screen_auto"), Number(changes, "min_rate"), Number(changes, "max_rate")));
        Assert.Equal(
            (90, 100, 100, 80, 1),
            (Number(changes, "limit_total_1"), Number(changes, "limit_slow_1"), Number(changes, "limit_fast_1"), Number(changes, "limit_cpu_1"), Number(changes, "auto_apply_power_1")));
        Assert.Equal((2, 2), (Number(changes, "keyboard_brightness"), Number(changes, "keyboard_brightness_ac")));
        Assert.Equal(unchecked((int)0xFFFF8000), Number(changes, "aura_color"));
    }

    [Fact]
    public void Settings_survive_the_way_through_the_configuration_file()
    {
        var settings = new GHelperProfileSettings(2, GHelperGpuModes.Optimized, 60, 0, new GHelperPowerLimits(45, 55, 65, 40), 1, 3, "#00FF7F", 2);

        IReadOnlyDictionary<string, JsonElement> config = Merge("""{ "gpu_mode": 1 }""", GHelperConfigMapper.ToChanges(settings));

        Assert.Equal(settings, GHelperConfigMapper.ReadSettings(config));
    }

    [Fact]
    public void Settings_that_a_profile_cannot_express_are_left_out()
    {
        GHelperProfileSettings settings = GHelperConfigMapper.ReadSettings(Json(
            """{ "performance_mode": 1, "gpu_mode": 2, "gpu_auto": 1, "charge_limit": 20, "screen_auto": 0, "max_rate": 120, "limit_total_1": 90 }"""));

        Assert.Equal(new GHelperProfileSettings(PerformanceMode: 1), settings);
    }

    [Fact]
    public void A_snapshot_takes_over_the_fan_curves_of_the_current_mode_only()
    {
        IReadOnlyDictionary<string, JsonElement> extras = GHelperConfigMapper.ReadModeExtras(Json(
            """{ "performance_mode": 1, "fan_profile_cpu_0": "00", "fan_profile_cpu_1": "01", "gpu_core_1": 100, "ui_mode": "dark" }"""));

        Assert.Equal(["fan_profile_cpu_1", "gpu_core_1"], extras.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("""{ "charge_limit": 80 }""", true)]
    [InlineData("""{ "charge_limit": "80" }""", true)]
    [InlineData("""{ "charge_limit": 60 }""", false)]
    [InlineData("{}", false)]
    public void A_profile_matches_by_meaning(string config, bool expected)
    {
        // 83 percent: a model that only knows 60, 80 and 100 stores 80.
        GHelperProfileDocument profile = Profile(new GHelperProfileSettings(ChargeLimitPercent: 83));

        Assert.Equal(expected, GHelperConfigMapper.Matches(profile, Json(config)));
    }

    [Fact]
    public void Extra_keys_match_by_value_and_null_matches_a_missing_key()
    {
        GHelperProfileDocument profile = Profile(null, Json("""{ "ui_mode": "dark", "gpu_core_0": 50, "gone": null }"""));

        Assert.True(GHelperConfigMapper.Matches(profile, Json("""{ "ui_mode": "dark", "gpu_core_0": 50.0 }""")));
        Assert.False(GHelperConfigMapper.Matches(profile, Json("""{ "ui_mode": "light", "gpu_core_0": 50 }""")));
        Assert.False(GHelperConfigMapper.Matches(profile, Json("""{ "ui_mode": "dark", "gpu_core_0": 50, "gone": 1 }""")));
    }

    internal static IReadOnlyDictionary<string, JsonElement> Json(string text) => GHelperConfigFile.Parse(Encoding.UTF8.GetBytes(text));

    private static IReadOnlyDictionary<string, JsonElement> Merge(string current, IReadOnlyDictionary<string, JsonElement> changes)
    {
        return GHelperConfigFile.Parse(GHelperConfigFile.Merge(Json(current), changes));
    }

    private static int Number(IReadOnlyDictionary<string, JsonElement> members, string key) => members[key].GetInt32();

    private static GHelperProfileDocument Profile(GHelperProfileSettings? settings, IReadOnlyDictionary<string, JsonElement>? extras = null)
    {
        return new GHelperProfileDocument(DocumentSchema.CurrentVersion, "test", "Test", settings, extras);
    }
}
