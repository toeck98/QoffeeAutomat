namespace QoffeeAutomat.Contracts.Config;

/// <summary>
/// A display profile document, <c>config/displays/&lt;id&gt;.json</c> (PLAN.md S06, D-054, T727): a saved monitor topology
/// (which monitors are on, where they are, their resolution, refresh rate, rotation, primary flag and optionally DPI scale and HDR)
/// that can be applied with the built-in action <see cref="DisplayNames.ActionName"/>. Enabled and exposed profiles are the options of
/// the generated select command <see cref="DisplayNames.CommandId"/>, so QoffeeLink v1 requires no wire changes. Members that the
/// schema requires have no default; a missing member is reported by <c>DocumentValidator</c>.
/// </summary>
/// <param name="SchemaVersion">The schema version, 1.</param>
/// <param name="Id">The profile id, <c>^[a-z][a-z0-9_]{0,62}$</c>; it is an option of the generated select command.</param>
/// <param name="Name">The display name.</param>
/// <param name="Monitors">The monitors of the topology; at least one entry, at least one of them enabled.</param>
/// <param name="Enabled">A disabled profile cannot be applied and is not an option in Home Assistant.</param>
/// <param name="ExposeToHa">Whether the profile is an option of the generated select command.</param>
/// <param name="Description">Optional description.</param>
/// <param name="Icon">Optional <c>mdi:</c> icon.</param>
/// <param name="Revision">Incremented by the store on every save.</param>
/// <param name="UpdatedAt">The time of the last save.</param>
/// <param name="Origin">Where the document was authored, see <see cref="DocumentOrigins"/>.</param>
public sealed record DisplayProfileDocument(
    int SchemaVersion,
    string Id,
    string Name,
    IReadOnlyList<DisplayMonitorConfig> Monitors,
    bool Enabled = true,
    bool ExposeToHa = true,
    string? Description = null,
    string? Icon = null,
    int? Revision = null,
    DateTimeOffset? UpdatedAt = null,
    string? Origin = null) : IConfigDocument;

/// <summary>
/// One monitor of a display profile. Windows identifies it by the stable <paramref name="DevicePath"/> of the monitor, falling back to the
/// EDID ids with <paramref name="TargetId"/> and finally the <paramref name="FriendlyName"/>; adapter LUIDs are never stored because they
/// change across reboots.
/// </summary>
/// <param name="DevicePath">The monitor device path (<c>monitorDevicePath</c> of the CCD API); the primary key for matching.</param>
/// <param name="FriendlyName">The monitor name shown to the user.</param>
/// <param name="TargetId">The CCD target id of the connector.</param>
/// <param name="EdidManufacturerId">The EDID manufacturer id.</param>
/// <param name="EdidProductCodeId">The EDID product code id.</param>
/// <param name="Enabled">Whether the monitor is part of the desktop.</param>
/// <param name="Primary">Whether it is the primary monitor (its position is 0,0).</param>
/// <param name="X">The x position of the top-left corner in the virtual desktop.</param>
/// <param name="Y">The y position of the top-left corner in the virtual desktop.</param>
/// <param name="Width">
/// The width in pixels of the mode. For a monitor turned by 90° or 270° the target is the orientation of the desktop (for example 1080×1920),
/// but Windows drivers report either the orientation of the panel (1920×1080) or that of the desktop, so both are accepted and a saved
/// size is never rewritten: <see cref="DisplayGeometry.Footprint"/> gives the area on the desktop for the layout and overlap checks, and
/// <see cref="DisplayGeometry.DimensionsMatch"/> compares a live size tolerantly with this one (the rotation is compared exactly).
/// </param>
/// <param name="Height">The height in pixels; see <paramref name="Width"/> for rotated monitors.</param>
/// <param name="RefreshRateHz">The refresh rate in hertz.</param>
/// <param name="Rotation">The rotation in degrees: 0, 90, 180 or 270.</param>
/// <param name="DpiScalePercent">Optional DPI scale in percent (100, 125, 150, ...); null leaves it unchanged.</param>
/// <param name="HdrEnabled">Optional HDR state; null leaves it unchanged.</param>
/// <param name="CloneGroup">Monitors with the same clone group number show the same picture; null means not cloned.</param>
public sealed record DisplayMonitorConfig(
    string DevicePath,
    string FriendlyName,
    uint TargetId,
    ushort EdidManufacturerId,
    ushort EdidProductCodeId,
    bool Enabled,
    bool Primary,
    int X,
    int Y,
    int Width,
    int Height,
    double RefreshRateHz,
    int Rotation = 0,
    int? DpiScalePercent = null,
    bool? HdrEnabled = null,
    int? CloneGroup = null);

/// <summary>The names and limits that display profiles use on the wire and in the API (PLAN.md S06, S11, D-054, T727).</summary>
public static class DisplayNames
{
    /// <summary>The id of the generated select command.</summary>
    public const string CommandId = "agent_display_profile";

    /// <summary>The id of the metric with the active profile.</summary>
    public const string MetricId = "display.profile";

    /// <summary>The name of the variable of the command and of the built-in action.</summary>
    public const string Variable = "Profile";

    /// <summary>The name of the built-in action that applies a profile.</summary>
    public const string ActionName = "display.apply_profile";

    /// <summary>The title of the built-in action in the editor.</summary>
    public const string ActionTitle = "Apply display profile";

    /// <summary>The description of the built-in action.</summary>
    public const string ActionDescription = "Applies a saved display profile: which monitors are on, their position, resolution, refresh rate, rotation, primary flag, DPI scale and HDR.";

    /// <summary>The default Material Design icon.</summary>
    public const string DefaultIcon = "mdi:monitor-multiple";

    /// <summary>The value of the metric when the live topology matches no enabled profile.</summary>
    public const string CustomProfileValue = "custom";

    /// <summary>The default time in seconds that a change waits for confirmation before it is reverted.</summary>
    public const int DefaultConfirmSeconds = 15;

    /// <summary>The smallest accepted confirmation time in seconds.</summary>
    public const int MinConfirmSeconds = 5;

    /// <summary>The largest accepted confirmation time in seconds.</summary>
    public const int MaxConfirmSeconds = 120;

    /// <summary>The longest time that applying a profile may take, in seconds.</summary>
    public const int CommandTimeoutSeconds = 60;

    /// <summary>The valid values of <see cref="DisplayMonitorConfig.Rotation"/>.</summary>
    public static IReadOnlyList<int> ValidRotations { get; } = [0, 90, 180, 270];
}
