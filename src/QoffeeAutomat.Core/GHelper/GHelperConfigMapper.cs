using System.Globalization;
using System.Text.Json;
using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// Translates between a G-Helper profile and the configuration file of G-Helper (PLAN.md S11, D-057, T728). The keys and their meaning are those
/// of the source code of G-Helper; the comments say where the obvious key is not enough.
/// </summary>
public static class GHelperConfigMapper
{
    private const string PerformanceModeKey = "performance_mode";
    private const string GpuModeKey = "gpu_mode";
    private const string GpuAutoKey = "gpu_auto";
    private const string GpuForceKey = "gpu_mode_force_set";
    private const string ChargeLimitKey = "charge_limit";
    private const string ScreenAutoKey = "screen_auto";
    private const string MinRateKey = "min_rate";
    private const string MaxRateKey = "max_rate";
    private const string KeyboardBrightnessKey = "keyboard_brightness";

    // Despite its name G-Helper uses this one on battery.
    private const string KeyboardBrightnessBatteryKey = "keyboard_brightness_ac";
    private const string AuraModeKey = "aura_mode";
    private const string AuraColorKey = "aura_color";
    private const string AuraSpeedKey = "aura_speed";
    private const int BatteryRefreshRate = 60;
    private const int NoFixedRate = -1;
    private const int UltimateGpuMode = 2;

    /// <summary>The keys of a performance mode (followed by <c>_&lt;mode&gt;</c>) that a snapshot takes over next to the form fields.</summary>
    private static readonly string[] ModeKeys =
    [
        "auto_apply",
        "auto_boost",
        "fan_profile_cpu",
        "fan_profile_gpu",
        "fan_profile_mid",
        "fan_profile_xgm",
        "gpu_boost",
        "gpu_clock_limit",
        "gpu_core",
        "gpu_memory",
        "gpu_power",
        "gpu_temp",
        "limit_cputemp",
        "powermode",
    ];

    /// <summary>The members that the form fields of a profile set.</summary>
    /// <param name="settings">The settings; null sets nothing.</param>
    /// <returns>The members.</returns>
    public static IReadOnlyDictionary<string, JsonElement> ToChanges(GHelperProfileSettings? settings)
    {
        var changes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (settings is null)
        {
            return changes;
        }

        if (settings.PerformanceMode is { } mode)
        {
            // At start G-Helper takes the mode that it remembers for the power source (0 battery, 1 mains, 2 USB-C), not performance_mode.
            Set(changes, PerformanceModeKey, mode);
            Set(changes, "performance_0", mode);
            Set(changes, "performance_1", mode);
            Set(changes, "performance_2", mode);

            if (settings.PowerLimits is { } limits)
            {
                // G-Helper silently ignores all limits when one of them is missing, so every one is written.
                (int total, int slow, int fast, int cpu) = Complete(limits);
                Set(changes, ModeKey("limit_total", mode), total);
                Set(changes, ModeKey("limit_slow", mode), slow);
                Set(changes, ModeKey("limit_fast", mode), fast);
                Set(changes, ModeKey("limit_cpu", mode), cpu);
                Set(changes, ModeKey("auto_apply_power", mode), 1);
            }
        }

        switch (settings.GpuMode)
        {
            case GHelperGpuModes.Eco or GHelperGpuModes.Standard:
                // Without the force flag G-Helper replaces gpu_mode with the state of the hardware when it starts.
                Set(changes, GpuModeKey, GpuNumber(settings.GpuMode));
                Set(changes, GpuAutoKey, 0);
                Set(changes, GpuForceKey, 1);
                break;
            case GHelperGpuModes.Optimized:
                Set(changes, GpuAutoKey, 1);
                break;
            default:
                break;
        }

        if (settings.ChargeLimitPercent is { } charge)
        {
            Set(changes, ChargeLimitKey, charge);
        }

        if (settings.RefreshRateHz is { } rate)
        {
            // There is no key for a fixed rate: the automatic mode with the same rate on battery and on mains power is one.
            bool automatic = rate == GHelperNames.AutomaticRefreshRate;
            Set(changes, ScreenAutoKey, 1);
            Set(changes, MinRateKey, automatic ? BatteryRefreshRate : rate);
            Set(changes, MaxRateKey, automatic ? NoFixedRate : rate);
        }

        if (settings.KeyboardBrightness is { } brightness)
        {
            Set(changes, KeyboardBrightnessKey, brightness);
            Set(changes, KeyboardBrightnessBatteryKey, brightness);
        }

        if (settings.KeyboardMode is { } auraMode)
        {
            Set(changes, AuraModeKey, auraMode);
        }

        if (TryParseColor(settings.KeyboardColor, out int color))
        {
            Set(changes, AuraColorKey, color);
        }

        if (settings.KeyboardSpeed is { } speed)
        {
            Set(changes, AuraSpeedKey, speed);
        }

        return changes;
    }

    /// <summary>All members that a profile sets or, with the value null, removes.</summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The members.</returns>
    public static IReadOnlyDictionary<string, JsonElement> ToChanges(GHelperProfileDocument profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var changes = new Dictionary<string, JsonElement>(ToChanges(profile.Settings), StringComparer.Ordinal);
        foreach ((string name, JsonElement value) in profile.ExtraConfig ?? new Dictionary<string, JsonElement>())
        {
            changes[name] = value;
        }

        return changes;
    }

    /// <summary>
    /// Whether the configuration of G-Helper has everything that a profile sets. It compares meanings, not members: G-Helper rewrites some
    /// members itself, for example the charge limit on models that only know 60, 80 and 100 percent.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <param name="config">The members of the configuration file.</param>
    /// <returns>True when the profile is in effect.</returns>
    public static bool Matches(GHelperProfileDocument profile, IReadOnlyDictionary<string, JsonElement> config)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(config);

        return MatchesSettings(profile.Settings ?? new GHelperProfileSettings(), config)
            && (profile.ExtraConfig ?? new Dictionary<string, JsonElement>()).All(extra => SameValue(extra.Value, config, extra.Key));
    }

    /// <summary>Reads the settings that the editor has form fields for.</summary>
    /// <param name="config">The members of the configuration file.</param>
    /// <returns>The settings; one that is missing, or that a profile cannot express, is null.</returns>
    public static GHelperProfileSettings ReadSettings(IReadOnlyDictionary<string, JsonElement> config)
    {
        ArgumentNullException.ThrowIfNull(config);

        int? mode = InRange(GetInt(config, PerformanceModeKey), 0, GHelperNames.MaxPerformanceMode);
        return new GHelperProfileSettings(
            mode,
            ReadGpuMode(config),
            InRange(GetInt(config, ChargeLimitKey), GHelperNames.MinChargeLimitPercent, 100),
            ReadRefreshRate(config),
            mode is { } number ? ReadPowerLimits(config, number) : null,
            InRange(GetInt(config, KeyboardBrightnessKey), 0, GHelperNames.MaxKeyboardBrightness),
            InRange(GetInt(config, AuraModeKey), 0, GHelperNames.MaxKeyboardMode),
            GetInt(config, AuraColorKey) is { } color ? "#" + (color & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture) : null,
            InRange(GetInt(config, AuraSpeedKey), 0, GHelperNames.MaxKeyboardSpeed));
    }

    /// <summary>Reads the settings of the current performance mode that have no form field, for example its fan curves.</summary>
    /// <param name="config">The members of the configuration file.</param>
    /// <returns>The members, ordered by name.</returns>
    public static IReadOnlyDictionary<string, JsonElement> ReadModeExtras(IReadOnlyDictionary<string, JsonElement> config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var extras = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (GetInt(config, PerformanceModeKey) is not { } mode)
        {
            return extras;
        }

        foreach (string key in ModeKeys.Select(name => ModeKey(name, mode)))
        {
            if (config.TryGetValue(key, out JsonElement value) && IsScalar(value))
            {
                extras[key] = value;
            }
        }

        return extras;
    }

    /// <summary>Whether a value may stand in the configuration of G-Helper, which is flat: a text, a number or a boolean.</summary>
    /// <param name="value">The value.</param>
    /// <returns>True for a scalar.</returns>
    public static bool IsScalar(JsonElement value)
    {
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
    }

    /// <summary>Converts <c>#RRGGBB</c> into the number that G-Helper stores (opaque ARGB as a signed integer).</summary>
    /// <param name="text">The colour.</param>
    /// <param name="color">The number.</param>
    /// <returns>False when the text is not a colour.</returns>
    public static bool TryParseColor(string? text, out int color)
    {
        color = 0;
        if (text is not { Length: 7 }
            || text[0] != '#'
            || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
        {
            return false;
        }

        color = unchecked((int)(0xFF000000 | rgb));
        return true;
    }

    /// <summary>
    /// The members that show whether somebody changed the settings that <see cref="GHelperApplyModes.Live"/> covers after a profile was
    /// applied that way.
    /// </summary>
    /// <param name="config">The members of the configuration file.</param>
    /// <returns>The performance mode and the charge limit.</returns>
    internal static (int? PerformanceMode, int? ChargeLimit) LiveFingerprint(IReadOnlyDictionary<string, JsonElement> config)
    {
        return (GetInt(config, PerformanceModeKey), GetInt(config, ChargeLimitKey));
    }

    private static bool MatchesSettings(GHelperProfileSettings wanted, IReadOnlyDictionary<string, JsonElement> config)
    {
        GHelperProfileSettings actual = ReadSettings(config);
        return (wanted.PerformanceMode is null || wanted.PerformanceMode == actual.PerformanceMode)
            && (wanted.GpuMode is null || string.Equals(wanted.GpuMode, actual.GpuMode, StringComparison.Ordinal))
            && (wanted.ChargeLimitPercent is not { } charge || actual.ChargeLimitPercent == charge || actual.ChargeLimitPercent == RoundCharge(charge))
            && (wanted.RefreshRateHz is null || wanted.RefreshRateHz == actual.RefreshRateHz)
            && (wanted.PowerLimits is null || (actual.PowerLimits is not null && Complete(wanted.PowerLimits) == Complete(actual.PowerLimits)))
            && (wanted.KeyboardBrightness is null || wanted.KeyboardBrightness == actual.KeyboardBrightness)
            && (wanted.KeyboardMode is null || wanted.KeyboardMode == actual.KeyboardMode)
            && (wanted.KeyboardColor is null || string.Equals(wanted.KeyboardColor, actual.KeyboardColor, StringComparison.OrdinalIgnoreCase))
            && (wanted.KeyboardSpeed is null || wanted.KeyboardSpeed == actual.KeyboardSpeed);
    }

    /// <summary>What G-Helper makes of a charge limit on models that only know 60, 80 and 100 percent.</summary>
    private static int RoundCharge(int percent)
    {
        return percent switch
        {
            > 85 => 100,
            >= 80 => 80,
            < 60 => 60,
            _ => percent,
        };
    }

    private static (int Total, int Slow, int Fast, int Cpu) Complete(GHelperPowerLimits limits)
    {
        int slow = limits.SlowWatts ?? limits.SustainedWatts;
        return (limits.SustainedWatts, slow, limits.FastWatts ?? slow, limits.CpuWatts ?? Math.Min(limits.SustainedWatts, GHelperNames.DefaultCpuWatts));
    }

    private static string? ReadGpuMode(IReadOnlyDictionary<string, JsonElement> config)
    {
        int? mode = GetInt(config, GpuModeKey);
        if (mode == UltimateGpuMode)
        {
            return null;
        }

        if (GetInt(config, GpuAutoKey) == 1)
        {
            return GHelperGpuModes.Optimized;
        }

        return mode switch
        {
            0 => GHelperGpuModes.Eco,
            1 => GHelperGpuModes.Standard,
            _ => null,
        };
    }

    private static int GpuNumber(string mode)
    {
        return mode == GHelperGpuModes.Eco ? 0 : 1;
    }

    private static int? ReadRefreshRate(IReadOnlyDictionary<string, JsonElement> config)
    {
        if (GetInt(config, ScreenAutoKey) != 1)
        {
            return null;
        }

        int min = GetInt(config, MinRateKey) ?? BatteryRefreshRate;
        int max = GetInt(config, MaxRateKey) ?? NoFixedRate;
        if (max <= 0)
        {
            return min == BatteryRefreshRate ? GHelperNames.AutomaticRefreshRate : null;
        }

        return min == max ? InRange(max, GHelperNames.MinRefreshRateHz, GHelperNames.MaxRefreshRateHz) : null;
    }

    private static GHelperPowerLimits? ReadPowerLimits(IReadOnlyDictionary<string, JsonElement> config, int mode)
    {
        int? Limit(string name) => InRange(GetInt(config, ModeKey(name, mode)), GHelperNames.MinWatts, GHelperNames.MaxWatts);

        return GetInt(config, ModeKey("auto_apply_power", mode)) == 1 && Limit("limit_total") is { } total
            ? new GHelperPowerLimits(total, Limit("limit_slow"), Limit("limit_fast"), Limit("limit_cpu"))
            : null;
    }

    private static string ModeKey(string name, int mode)
    {
        return name + "_" + mode.ToString(CultureInfo.InvariantCulture);
    }

    private static int? InRange(int? value, int min, int max)
    {
        return value is { } number && number >= min && number <= max ? number : null;
    }

    private static void Set(Dictionary<string, JsonElement> changes, string key, int value)
    {
        using JsonDocument document = JsonDocument.Parse(value.ToString(CultureInfo.InvariantCulture));
        changes[key] = document.RootElement.Clone();
    }

    /// <summary>Reads a number like G-Helper, which also accepts it as text.</summary>
    private static int? GetInt(IReadOnlyDictionary<string, JsonElement> config, string key)
    {
        return config.TryGetValue(key, out JsonElement value)
            && Text(value) is { } text
            && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)
                ? number
                : null;
    }

    private static bool SameValue(JsonElement wanted, IReadOnlyDictionary<string, JsonElement> config, string key)
    {
        string? expected = Text(wanted);
        string? actual = config.TryGetValue(key, out JsonElement value) ? Text(value) : null;
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return true;
        }

        return decimal.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal left)
            && decimal.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal right)
            && left == right;
    }

    private static string? Text(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText(),
        };
    }
}
