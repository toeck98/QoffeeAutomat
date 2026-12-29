using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Tests.GHelper;

/// <summary>Changing the ASUS firmware without G-Helper (<see cref="AsusLiveControl"/>, D-058, T728).</summary>
[Trait("Category", "GHelper")]
public sealed class AsusLiveControlTests
{
    private const uint Present = 0x00010000;

    private readonly FakeFirmware _firmware = new();
    private readonly AsusLiveControl _control;

    public AsusLiveControlTests()
    {
        _control = new AsusLiveControl(_firmware);
    }

    [Fact]
    public void A_PC_without_the_interface_offers_nothing_and_says_why()
    {
        GHelperLiveCapability capability = _control.Probe();

        Assert.False(capability.Any);
        Assert.Contains("AsusAtkWmi_WMNB", capability.Message, StringComparison.Ordinal);
        ExecutionResult result = _control.Apply(1, null);
        Assert.Equal(ErrorCodes.BadRequest, result.ErrorCode);
        Assert.Empty(_firmware.Written);
    }

    [Theory]
    [InlineData(0, 0u)]
    [InlineData(1, 1u)]
    [InlineData(2, 2u)]
    public void ROG_models_take_the_mode_as_it_is(int mode, uint expected)
    {
        _firmware.Status[AsusLiveControl.PerformanceModeDevice] = Present;

        Assert.True(_control.Apply(mode, null).Succeeded);

        Assert.Equal([(AsusLiveControl.PerformanceModeDevice, expected)], _firmware.Written);
    }

    [Theory]
    [InlineData(0, 0u)]
    [InlineData(1, 2u)]
    [InlineData(2, 1u)]
    public void Vivobook_models_have_Turbo_and_Silent_swapped(int mode, uint expected)
    {
        _firmware.Status[AsusLiveControl.PerformanceModeDevice] = 0;
        _firmware.Status[AsusLiveControl.VivobookModeDevice] = Present;

        Assert.True(_control.Apply(mode, null).Succeeded);

        Assert.Equal([(AsusLiveControl.VivobookModeDevice, expected)], _firmware.Written);
    }

    [Fact]
    public void Nothing_is_changed_when_one_of_the_settings_is_missing()
    {
        _firmware.Status[AsusLiveControl.PerformanceModeDevice] = Present;
        _firmware.Status[AsusLiveControl.ChargeLimitDevice] = 0;

        ExecutionResult result = _control.Apply(1, 80);

        Assert.False(result.Succeeded);
        Assert.Contains("charge limit", result.StandardError, StringComparison.Ordinal);
        Assert.Empty(_firmware.Written);
    }

    [Fact]
    public void Values_that_the_firmware_does_not_know_are_refused()
    {
        _firmware.Status[AsusLiveControl.PerformanceModeDevice] = Present;
        _firmware.Status[AsusLiveControl.ChargeLimitDevice] = Present;

        Assert.Equal(ErrorCodes.InvalidVars, _control.Apply(3, null).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidVars, _control.Apply(null, 20).ErrorCode);
        Assert.Empty(_firmware.Written);
        Assert.True(_control.Probe() is { PerformanceMode: true, ChargeLimit: true, Message: null });
    }

    [Fact]
    public void A_refusal_of_the_firmware_is_an_error()
    {
        _firmware.Status[AsusLiveControl.ChargeLimitDevice] = Present;
        _firmware.Accepts = false;

        Assert.Equal(ErrorCodes.Internal, _control.Apply(null, 80).ErrorCode);
    }

    private sealed class FakeFirmware : IAsusFirmware
    {
        public Dictionary<uint, uint> Status { get; } = [];

        public List<(uint Device, uint Value)> Written { get; } = [];

        public bool Accepts { get; set; } = true;

        public uint? GetStatus(uint deviceId) => Status.TryGetValue(deviceId, out uint status) ? status : null;

        public bool SetStatus(uint deviceId, uint value)
        {
            Written.Add((deviceId, value));
            return Accepts;
        }
    }
}
