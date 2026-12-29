using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>The two methods of the ASUS firmware interface (WMI class <c>AsusAtkWmi_WMNB</c>) that are used.</summary>
public interface IAsusFirmware
{
    /// <summary>Reads the status of a device (<c>DSTS</c>).</summary>
    /// <param name="deviceId">The device.</param>
    /// <returns>The raw status; null when the interface does not exist or does not answer.</returns>
    uint? GetStatus(uint deviceId);

    /// <summary>Sets a device (<c>DEVS</c>).</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="value">The value.</param>
    /// <returns>True when the firmware accepted it.</returns>
    bool SetStatus(uint deviceId, uint value);
}

/// <summary>
/// Changes the performance mode and the charge limit directly in the firmware (PLAN.md S11, D-058, T728), the settings that take effect at once
/// and that G-Helper does not have to follow up on. The graphics card is left to G-Helper on purpose: switching it off while a program uses it
/// needs the checks that G-Helper does.
/// </summary>
public sealed class AsusLiveControl
{
    /// <summary>The performance mode of ROG and TUF models: 0 Balanced, 1 Turbo, 2 Silent.</summary>
    public const uint PerformanceModeDevice = 0x00120075;

    /// <summary>The performance mode of Vivobook and Zenbook models, where Turbo is 2 and Silent is 1.</summary>
    public const uint VivobookModeDevice = 0x00110019;

    /// <summary>The battery charge limit in percent.</summary>
    public const uint ChargeLimitDevice = 0x00120057;

    /// <summary>The bit in the status that says that the model has the device.</summary>
    private const uint PresenceBit = 0x00010000;

    private readonly IAsusFirmware _firmware;

    /// <summary>Creates the control.</summary>
    /// <param name="firmware">The firmware interface.</param>
    public AsusLiveControl(IAsusFirmware firmware)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        _firmware = firmware;
    }

    /// <summary>Asks the firmware what the model has.</summary>
    /// <returns>The capability.</returns>
    public GHelperLiveCapability Probe()
    {
        uint? performance = _firmware.GetStatus(PerformanceModeDevice);
        uint? charge = _firmware.GetStatus(ChargeLimitDevice);
        if (performance is null && charge is null)
        {
            return new GHelperLiveCapability(false, false, "This PC has no ASUS firmware interface (WMI class AsusAtkWmi_WMNB).");
        }

        bool hasPerformance = IsPresent(performance) || IsPresent(_firmware.GetStatus(VivobookModeDevice));
        bool hasCharge = IsPresent(charge);
        string? message = (hasPerformance, hasCharge) switch
        {
            (true, true) => null,
            (true, false) => "The firmware of this model does not offer the charge limit.",
            (false, true) => "The firmware of this model does not offer the performance mode.",
            _ => "The firmware of this model offers neither the performance mode nor the charge limit.",
        };
        return new GHelperLiveCapability(hasPerformance, hasCharge, message);
    }

    /// <summary>Changes the settings. Nothing is changed when one of them is not available.</summary>
    /// <param name="performanceMode">The performance mode, 0 to 2; null leaves it.</param>
    /// <param name="chargeLimitPercent">The charge limit; null leaves it.</param>
    /// <returns>The outcome.</returns>
    public ExecutionResult Apply(int? performanceMode, int? chargeLimitPercent)
    {
        if (performanceMode is < 0 or > GHelperNames.MaxFirmwarePerformanceMode
            || chargeLimitPercent is < GHelperNames.MinChargeLimitPercent or > 100)
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "The firmware accepts only the performance modes 0 to 2 and a charge limit of 40 to 100 percent.");
        }

        GHelperLiveCapability capability = Probe();
        if ((performanceMode is not null && !capability.PerformanceMode) || (chargeLimitPercent is not null && !capability.ChargeLimit))
        {
            return ExecutionResult.Failure(ErrorCodes.BadRequest, capability.Message ?? "The firmware does not offer this setting.");
        }

        if (performanceMode is { } mode)
        {
            bool rog = IsPresent(_firmware.GetStatus(PerformanceModeDevice));
            uint value = rog || mode == 0 ? (uint)mode : (uint)(3 - mode);
            if (!_firmware.SetStatus(rog ? PerformanceModeDevice : VivobookModeDevice, value))
            {
                return ExecutionResult.Failure(ErrorCodes.Internal, "The firmware refused the performance mode.");
            }
        }

        if (chargeLimitPercent is { } charge && !_firmware.SetStatus(ChargeLimitDevice, (uint)charge))
        {
            return ExecutionResult.Failure(
                ErrorCodes.Internal,
                performanceMode is null ? "The firmware refused the charge limit." : "The performance mode was set, but the firmware refused the charge limit.");
        }

        return new ExecutionResult(0, "The firmware accepted the settings.", string.Empty);
    }

    private static bool IsPresent(uint? status)
    {
        return status is { } value && (value & PresenceBit) != 0;
    }
}
