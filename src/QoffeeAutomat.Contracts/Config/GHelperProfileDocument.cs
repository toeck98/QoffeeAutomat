using System.Text.Json;

namespace QoffeeAutomat.Contracts.Config;

/// <summary>
/// A G-Helper profile document, <c>config/ghelper/&lt;id&gt;.json</c> (PLAN.md S06, D-057, T728): a set of settings of the tool G-Helper for
/// ASUS laptops that can be applied with the built-in action <see cref="GHelperNames.ActionName"/>. A setting that is absent stays as it is in
/// G-Helper. Enabled and exposed profiles are the options of the generated select command <see cref="GHelperNames.CommandId"/>, so QoffeeLink
/// v1 requires no wire changes.
/// </summary>
/// <param name="SchemaVersion">The schema version, 1.</param>
/// <param name="Id">The profile id, <c>^[a-z][a-z0-9_]{0,62}$</c>, but not <see cref="GHelperNames.CustomProfileValue"/>; it is an option of the generated select command.</param>
/// <param name="Name">The display name.</param>
/// <param name="Settings">The settings that the editor shows as form fields.</param>
/// <param name="ExtraConfig">
/// Further keys of the configuration file of G-Helper with their raw values (text, number or boolean), for example fan curves. Null as a value
/// removes the key. A key that <paramref name="Settings"/> already writes is an error.
/// </param>
/// <param name="ApplyMode">How the profile is applied, one of <see cref="GHelperApplyModes"/>.</param>
/// <param name="FallbackToRestart">With <see cref="GHelperApplyModes.Live"/>: whether the profile is applied with a restart when the live way is not available.</param>
/// <param name="Enabled">A disabled profile cannot be applied and is not an option in Home Assistant.</param>
/// <param name="ExposeToHa">Whether the profile is an option of the generated select command.</param>
/// <param name="Description">Optional description.</param>
/// <param name="Icon">Optional <c>mdi:</c> icon.</param>
/// <param name="Revision">Incremented by the store on every save.</param>
/// <param name="UpdatedAt">The time of the last save.</param>
/// <param name="Origin">Where the document was authored, see <see cref="DocumentOrigins"/>.</param>
public sealed record GHelperProfileDocument(
    int SchemaVersion,
    string Id,
    string Name,
    GHelperProfileSettings? Settings = null,
    IReadOnlyDictionary<string, JsonElement>? ExtraConfig = null,
    string ApplyMode = GHelperApplyModes.Restart,
    bool FallbackToRestart = true,
    bool Enabled = true,
    bool ExposeToHa = true,
    string? Description = null,
    string? Icon = null,
    int? Revision = null,
    DateTimeOffset? UpdatedAt = null,
    string? Origin = null) : IConfigDocument;

/// <summary>The settings of G-Helper that a profile can set through form fields. Null leaves a setting unchanged.</summary>
/// <param name="PerformanceMode">The performance mode: 0 Balanced, 1 Turbo, 2 Silent, 3 to 19 a custom mode of G-Helper.</param>
/// <param name="GpuMode">The GPU mode, one of <see cref="GHelperGpuModes"/>. Ultimate is not offered: it needs a reboot and G-Helper takes it from the hardware.</param>
/// <param name="ChargeLimitPercent">The battery charge limit in percent, 40 to 100. Some models round it to 60, 80 or 100.</param>
/// <param name="RefreshRateHz">The refresh rate of the built-in screen in hertz; <see cref="GHelperNames.AutomaticRefreshRate"/> is the automatic mode (highest rate on mains power, 60 Hz on battery).</param>
/// <param name="PowerLimits">The power limits of <paramref name="PerformanceMode"/>, which is required with them.</param>
/// <param name="KeyboardBrightness">The brightness of the keyboard light on mains power and on battery, 0 (off) to 3.</param>
/// <param name="KeyboardMode">The Aura mode of the keyboard as a number of G-Helper, for example 0 static, 1 breathe, 2 colour cycle, 3 rainbow.</param>
/// <param name="KeyboardColor">The colour of the keyboard light as <c>#RRGGBB</c>.</param>
/// <param name="KeyboardSpeed">The speed of the keyboard animation: 0 slow, 1 normal, 2 fast.</param>
public sealed record GHelperProfileSettings(
    int? PerformanceMode = null,
    string? GpuMode = null,
    int? ChargeLimitPercent = null,
    int? RefreshRateHz = null,
    GHelperPowerLimits? PowerLimits = null,
    int? KeyboardBrightness = null,
    int? KeyboardMode = null,
    string? KeyboardColor = null,
    int? KeyboardSpeed = null)
{
    /// <summary>Whether no setting is set.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => this == new GHelperProfileSettings();
}

/// <summary>
/// The power limits of a performance mode in watts. G-Helper ignores all of them when one is missing or outside the range of the model, so
/// absent ones are filled from <paramref name="SustainedWatts"/> when the profile is applied.
/// </summary>
/// <param name="SustainedWatts">The sustained limit of the platform (SPL, PL1).</param>
/// <param name="SlowWatts">The slow boost limit (sPPT, PL2); absent means the sustained limit.</param>
/// <param name="FastWatts">The fast boost limit (fPPT); absent means the slow limit.</param>
/// <param name="CpuWatts">The limit of the processor on models that have one; absent means the sustained limit, at most <see cref="GHelperNames.DefaultCpuWatts"/>.</param>
public sealed record GHelperPowerLimits(int SustainedWatts, int? SlowWatts = null, int? FastWatts = null, int? CpuWatts = null);

/// <summary>The values of <see cref="GHelperProfileDocument.ApplyMode"/>.</summary>
public static class GHelperApplyModes
{
    /// <summary>Merge the settings into the configuration file of G-Helper and restart G-Helper. Works for every setting.</summary>
    public const string Restart = "restart";

    /// <summary>Set the hardware directly through the ASUS WMI interface, without a restart. Only for the performance mode (0 to 2) and the charge limit.</summary>
    public const string Live = "live";

    /// <summary>All values.</summary>
    public static IReadOnlyList<string> All { get; } = [Restart, Live];
}

/// <summary>The values of <see cref="GHelperProfileSettings.GpuMode"/>.</summary>
public static class GHelperGpuModes
{
    /// <summary>The dedicated graphics card is off.</summary>
    public const string Eco = "eco";

    /// <summary>Both graphics cards are available.</summary>
    public const string Standard = "standard";

    /// <summary>G-Helper switches between Eco on battery and Standard on mains power.</summary>
    public const string Optimized = "optimized";

    /// <summary>All values.</summary>
    public static IReadOnlyList<string> All { get; } = [Eco, Standard, Optimized];
}

/// <summary>The names and limits of the G-Helper profiles (PLAN.md S06, S11, D-057, T728).</summary>
public static class GHelperNames
{
    /// <summary>The id of the generated select command.</summary>
    public const string CommandId = "agent_ghelper_profile";

    /// <summary>The id of the metric with the active profile.</summary>
    public const string MetricId = "ghelper.profile";

    /// <summary>The name of the variable of the command and of the built-in action.</summary>
    public const string Variable = "Profile";

    /// <summary>The name of the built-in action that applies a profile.</summary>
    public const string ActionName = "ghelper.apply_profile";

    /// <summary>The title of the built-in action in the editor.</summary>
    public const string ActionTitle = "Apply G-Helper profile";

    /// <summary>The description of the built-in action.</summary>
    public const string ActionDescription = "Applies a saved G-Helper profile on an ASUS laptop: performance mode, GPU mode, charge limit, refresh rate, power limits, keyboard light and further settings of G-Helper.";

    /// <summary>The default Material Design icon.</summary>
    public const string DefaultIcon = "mdi:laptop";

    /// <summary>The value of the metric when the settings of G-Helper match no enabled profile; not allowed as a profile id.</summary>
    public const string CustomProfileValue = "custom";

    /// <summary>The longest time that applying a profile may take, in seconds.</summary>
    public const int CommandTimeoutSeconds = 90;

    /// <summary>The file name of the program; nothing else is ever started or stopped.</summary>
    public const string ExecutableName = "GHelper.exe";

    /// <summary>The value of <see cref="GHelperProfileSettings.RefreshRateHz"/> for the automatic mode.</summary>
    public const int AutomaticRefreshRate = 0;

    /// <summary>The smallest fixed refresh rate.</summary>
    public const int MinRefreshRateHz = 30;

    /// <summary>The largest fixed refresh rate.</summary>
    public const int MaxRefreshRateHz = 1000;

    /// <summary>The highest number of a performance mode.</summary>
    public const int MaxPerformanceMode = 19;

    /// <summary>The highest performance mode that the firmware knows itself; custom modes only exist in G-Helper.</summary>
    public const int MaxFirmwarePerformanceMode = 2;

    /// <summary>The smallest charge limit in percent.</summary>
    public const int MinChargeLimitPercent = 40;

    /// <summary>The smallest power limit in watts.</summary>
    public const int MinWatts = 5;

    /// <summary>The largest power limit in watts; G-Helper applies the lower limit of the model.</summary>
    public const int MaxWatts = 250;

    /// <summary>The processor limit that is used at most when a profile does not name one.</summary>
    public const int DefaultCpuWatts = 80;

    /// <summary>The highest brightness of the keyboard light.</summary>
    public const int MaxKeyboardBrightness = 3;

    /// <summary>The highest number of an Aura mode that is accepted.</summary>
    public const int MaxKeyboardMode = 255;

    /// <summary>The highest speed of the keyboard animation.</summary>
    public const int MaxKeyboardSpeed = 2;

    /// <summary>The largest number of keys in <see cref="GHelperProfileDocument.ExtraConfig"/>.</summary>
    public const int MaxExtraKeys = 200;

    /// <summary>The longest text value in <see cref="GHelperProfileDocument.ExtraConfig"/>.</summary>
    public const int MaxExtraTextLength = 4096;
}
