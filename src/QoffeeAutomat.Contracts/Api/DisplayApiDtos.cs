using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Contracts.Api;

/// <summary>
/// One monitor of the live topology (<c>GET /api/v1/displays/current</c>, PLAN.md S08, D-054, T727): everything of
/// <see cref="DisplayMonitorConfig"/> plus what the monitor supports.
/// </summary>
/// <param name="DevicePath">The monitor device path.</param>
/// <param name="FriendlyName">The monitor name.</param>
/// <param name="TargetId">The CCD target id.</param>
/// <param name="EdidManufacturerId">The EDID manufacturer id.</param>
/// <param name="EdidProductCodeId">The EDID product code id.</param>
/// <param name="Enabled">Whether the monitor is part of the desktop right now.</param>
/// <param name="Primary">Whether it is the primary monitor.</param>
/// <param name="X">The x position.</param>
/// <param name="Y">The y position.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="RefreshRateHz">The refresh rate in hertz.</param>
/// <param name="Rotation">The rotation in degrees.</param>
/// <param name="DpiScalePercent">The DPI scale in percent when known.</param>
/// <param name="HdrEnabled">The HDR state when the monitor supports it.</param>
/// <param name="CloneGroup">The clone group number when the monitor shows the same picture as another one.</param>
/// <param name="SupportedDpiScales">The DPI scales in percent that the monitor offers; empty when unknown.</param>
/// <param name="HdrSupported">Whether the monitor can show HDR.</param>
public sealed record DisplayMonitorLive(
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
    int? CloneGroup = null,
    IReadOnlyList<int>? SupportedDpiScales = null,
    bool HdrSupported = false)
{
    /// <summary>Returns the part of the monitor that a profile stores.</summary>
    /// <returns>The monitor configuration.</returns>
    public DisplayMonitorConfig ToConfig()
    {
        return new DisplayMonitorConfig(
            DevicePath,
            FriendlyName,
            TargetId,
            EdidManufacturerId,
            EdidProductCodeId,
            Enabled,
            Primary,
            X,
            Y,
            Width,
            Height,
            RefreshRateHz,
            Rotation,
            DpiScalePercent,
            HdrEnabled,
            CloneGroup);
    }

    /// <summary>Builds a live monitor from a stored one, without capabilities.</summary>
    /// <param name="config">The stored monitor.</param>
    /// <returns>The live monitor.</returns>
    public static DisplayMonitorLive FromConfig(DisplayMonitorConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        return new DisplayMonitorLive(
            config.DevicePath,
            config.FriendlyName,
            config.TargetId,
            config.EdidManufacturerId,
            config.EdidProductCodeId,
            config.Enabled,
            config.Primary,
            config.X,
            config.Y,
            config.Width,
            config.Height,
            config.RefreshRateHz,
            config.Rotation,
            config.DpiScalePercent,
            config.HdrEnabled,
            config.CloneGroup);
    }
}

/// <summary>Response of <c>GET /api/v1/displays/current</c>: the live topology and the state of the safety net.</summary>
/// <param name="Monitors">All monitors that the graphics driver knows, enabled or not.</param>
/// <param name="ActiveProfileId">The id of the enabled profile that matches the topology; null for a custom topology.</param>
/// <param name="PendingConfirmation">True while an applied change waits for confirmation and is reverted when the time runs out.</param>
/// <param name="RevertInSeconds">The seconds that remain until the change is reverted; null when nothing is pending.</param>
/// <param name="Supported">False when this platform or session cannot read or change the display configuration.</param>
public sealed record DisplayTopologySnapshot(
    IReadOnlyList<DisplayMonitorLive> Monitors,
    string? ActiveProfileId,
    bool PendingConfirmation,
    int? RevertInSeconds,
    bool Supported);

/// <summary>Response of <c>GET /api/v1/displays/profiles</c>.</summary>
/// <param name="Profiles">All display profiles, ordered by id.</param>
/// <param name="ActiveProfileId">The id of the enabled profile that matches the live topology; null for a custom topology.</param>
/// <param name="PendingConfirmation">True while an applied change waits for confirmation.</param>
/// <param name="RevertInSeconds">The seconds that remain until the change is reverted; null when nothing is pending.</param>
public sealed record DisplayProfileList(
    IReadOnlyList<DisplayProfileDocument> Profiles,
    string? ActiveProfileId,
    bool PendingConfirmation,
    int? RevertInSeconds);

/// <summary>Optional body of <c>POST /api/v1/displays/profiles/{id}/apply</c>.</summary>
/// <param name="ConfirmSeconds">When set (5..120), the change is reverted unless it is confirmed within this time; null applies it for good.</param>
public sealed record DisplayApplyRequest(int? ConfirmSeconds = null);

/// <summary>Response of applying a profile, confirming or reverting a change.</summary>
/// <param name="Applied">Whether the operation took effect.</param>
/// <param name="Message">What happened, or why not.</param>
/// <param name="PendingConfirmation">True while the change waits for confirmation.</param>
/// <param name="RevertInSeconds">The seconds that remain until the change is reverted; null when nothing is pending.</param>
/// <param name="ErrorCode">A QoffeeLink error code such as <c>no_session</c> or <c>invalid_vars</c> when the operation did not take effect.</param>
public sealed record DisplayApplyResult(
    bool Applied,
    string Message,
    bool PendingConfirmation,
    int? RevertInSeconds,
    string? ErrorCode = null);
