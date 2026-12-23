using System.Runtime.InteropServices;
using QoffeeAutomat.SessionHost.Audio;
using QoffeeAutomat.SessionHost.Metrics;

namespace QoffeeAutomat.Platform.Windows.Tests.Audio;

/// <summary>The master volume of one fake endpoint; every call answers what the test set.</summary>
internal sealed class FakeVolumeControl : IAudioVolumeControl
{
    public float Level { get; set; } = 0.42f;

    public bool Muted { get; set; }

    /// <summary>The HRESULT of <see cref="GetMute"/>; negative makes it fail.</summary>
    public int GetMuteResult { get; set; }

    /// <summary>The HRESULT of <see cref="SetMute"/>; negative makes it fail without changing anything.</summary>
    public int SetMuteResult { get; set; }

    public int MuteWrites { get; private set; }

    public int GetMasterVolumeLevelScalar(out float level)
    {
        level = Level;
        return 0;
    }

    public int SetMasterVolumeLevelScalar(float level)
    {
        Level = level;
        return 0;
    }

    public int GetMute(out bool muted)
    {
        muted = Muted;
        return GetMuteResult;
    }

    public int SetMute(bool muted)
    {
        if (SetMuteResult < 0)
        {
            return SetMuteResult;
        }

        MuteWrites++;
        Muted = muted;
        return 0;
    }
}

/// <summary>Core Audio with a default device per role, or an HRESULT, or an exception; it records which roles were asked.</summary>
internal sealed class FakeCoreAudioAccess : ICoreAudioEndpointAccess
{
    public Dictionary<AudioRole, FakeVolumeControl> Devices { get; } = [];

    /// <summary>The HRESULT that finding the device of a role returns instead of the device.</summary>
    public Dictionary<AudioRole, int> Errors { get; } = [];

    public Exception? Failure { get; set; }

    public List<AudioRole> Calls { get; } = [];

    public int Use(AudioRole role, Func<IAudioVolumeControl, int> operation)
    {
        Calls.Add(role);
        if (Failure is not null)
        {
            throw Failure;
        }

        if (Errors.TryGetValue(role, out int error))
        {
            return error;
        }

        return Devices.TryGetValue(role, out FakeVolumeControl? volume) ? operation(volume) : CoreAudioErrors.NotFound;
    }
}

/// <summary>
/// The master volume of the session helper (PLAN.md S06, S11, T305, T306, D-055) against a fake Core Audio: the role
/// <c>eConsole</c> first and <c>eMultimedia</c> only when it has no device, the messages of a failed action, the throttled
/// warnings of a failing read, and <c>audio.toggle_mute</c>. The COM calls themselves are covered by the Windows-only test of the
/// real endpoint.
/// </summary>
[Trait("Category", "AudioDevices")]
public sealed class CoreAudioEndpointTests
{
    private const int GenericFailure = unchecked((int)0x80004005);

    private readonly FakeCoreAudioAccess _access = new();
    private readonly RecordingLog _log = new();
    private readonly ManualTime _time = new();

    private CoreAudioEndpointControl NewControl() => new(_log, _access, _time);

    /// <summary>The message of a failed change; fails the test when the change succeeded.</summary>
    private static string ProblemOf(AudioEndpointResult result)
    {
        Assert.False(result.Succeeded);
        return Assert.IsType<string>(result.Problem);
    }

    // ------------------------------------------------------------------
    // Roles
    // ------------------------------------------------------------------

    [Fact]
    public void The_console_role_is_used_first_like_the_default_device_of_the_sound_settings()
    {
        _access.Devices[AudioRole.Console] = new FakeVolumeControl { Level = 0.42f, Muted = true };
        _access.Devices[AudioRole.Multimedia] = new FakeVolumeControl { Level = 0.9f };

        AudioEndpointState? state = NewControl().Read();

        Assert.Equal(new AudioEndpointState(42, true), state);
        Assert.Equal([AudioRole.Console], _access.Calls);
        Assert.Empty(_log.Warnings);
        Assert.Empty(_log.Infos);
    }

    [Fact]
    public void Only_a_console_role_without_a_device_falls_back_to_the_multimedia_role()
    {
        _access.Devices[AudioRole.Multimedia] = new FakeVolumeControl { Level = 0.25f };

        AudioEndpointState? state = NewControl().Read();

        Assert.Equal(new AudioEndpointState(25, false), state);
        Assert.Equal([AudioRole.Console, AudioRole.Multimedia], _access.Calls);
        Assert.Contains(_log.Infos, line => line.Contains("eMultimedia", StringComparison.Ordinal));
    }

    [Fact]
    public void Another_failure_of_the_console_role_is_not_hidden_by_the_multimedia_role()
    {
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;
        _access.Devices[AudioRole.Multimedia] = new FakeVolumeControl();

        Assert.Null(NewControl().Read());
        Assert.Equal([AudioRole.Console], _access.Calls);
    }

    [Fact]
    public void An_operation_that_ran_is_never_repeated_on_the_other_role()
    {
        _access.Devices[AudioRole.Console] = new FakeVolumeControl { SetMuteResult = CoreAudioErrors.NotFound };
        _access.Devices[AudioRole.Multimedia] = new FakeVolumeControl();

        AudioEndpointResult result = NewControl().ToggleMute();

        Assert.False(result.Succeeded);
        Assert.Equal([AudioRole.Console], _access.Calls);
        Assert.Equal(0, _access.Devices[AudioRole.Multimedia].MuteWrites);
    }

    [Fact]
    public void Without_any_device_both_roles_are_asked_and_the_diagnosis_says_so()
    {
        CoreAudioEndpointControl control = NewControl();

        Assert.Null(control.Read());

        Assert.Equal([AudioRole.Console, AudioRole.Multimedia], _access.Calls);
        string warning = Assert.Single(_log.Warnings);
        Assert.Contains("0x80070490", warning, StringComparison.Ordinal);
        Assert.Contains("eMultimedia", warning, StringComparison.Ordinal);
        Assert.Contains("eConsole has no default device", warning, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Messages of the actions
    // ------------------------------------------------------------------

    [Fact]
    public void A_missing_device_is_named_as_such()
    {
        string problem = ProblemOf(NewControl().SetVolume(30));

        Assert.Equal("There is no default audio playback device (E_NOTFOUND, 0x80070490).", problem);
    }

    [Fact]
    public void A_stopped_audio_service_is_named_as_such()
    {
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;

        string problem = ProblemOf(NewControl().SetMute(true));

        Assert.Contains("audio service (Audiosrv) is not running", problem, StringComparison.Ordinal);
        Assert.Contains("AUDCLNT_E_SERVICE_NOT_RUNNING", problem, StringComparison.Ordinal);
        Assert.Contains("0x88890010", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Any_other_failure_names_the_hresult_and_the_type_of_the_exception()
    {
#pragma warning disable CA2201 // Simulates a COM failure returned by Core Audio.
        _access.Failure = new COMException("Unspecified error", GenericFailure);
#pragma warning restore CA2201

        string problem = ProblemOf(NewControl().ToggleMute());

        Assert.Contains("0x80004005", problem, StringComparison.Ordinal);
        Assert.Contains("COMException: Unspecified error", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_cast_of_the_interop_layer_is_reported_with_its_hresult()
    {
        _access.Failure = new InvalidCastException("Unable to cast the COM object.");

        string problem = ProblemOf(NewControl().SetVolume(10));

        Assert.Contains("0x80004002", problem, StringComparison.Ordinal);
        Assert.Contains("InvalidCastException", problem, StringComparison.Ordinal);
        string warning = Assert.Single(_log.Warnings);
        Assert.Contains("Setting the volume", warning, StringComparison.Ordinal);
        Assert.Contains("eConsole", warning, StringComparison.Ordinal);
        Assert.Contains("0x80004002", warning, StringComparison.Ordinal);
        Assert.Contains("InvalidCastException", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_failed_action_is_logged_because_somebody_asked_for_it()
    {
        CoreAudioEndpointControl control = NewControl();

        control.SetVolume(10);
        control.SetVolume(20);
        control.SetMute(false);

        Assert.Equal(3, _log.Warnings.Count);
    }

    [Theory]
    [InlineData(-5.0, 0f)]
    [InlineData(55.0, 0.55f)]
    [InlineData(150.0, 1f)]
    public void The_volume_is_clamped_to_the_range_of_the_device(double percent, float expected)
    {
        var volume = new FakeVolumeControl();
        _access.Devices[AudioRole.Console] = volume;

        AudioEndpointResult result = NewControl().SetVolume(percent);

        Assert.True(result.Succeeded);
        Assert.Equal(expected, volume.Level, 3);
    }

    // ------------------------------------------------------------------
    // Toggle
    // ------------------------------------------------------------------

    [Fact]
    public void Toggle_mute_inverts_the_state_in_one_opening_of_the_device()
    {
        var volume = new FakeVolumeControl { Muted = false };
        _access.Devices[AudioRole.Console] = volume;
        CoreAudioEndpointControl control = NewControl();

        AudioEndpointResult first = control.ToggleMute();
        AudioEndpointResult second = control.ToggleMute();

        Assert.True(first.Succeeded);
        Assert.True(first.IsMuted);
        Assert.True(second.Succeeded);
        Assert.False(second.IsMuted);
        Assert.False(volume.Muted);
        Assert.Equal(2, volume.MuteWrites);
        Assert.Equal([AudioRole.Console, AudioRole.Console], _access.Calls);
    }

    [Fact]
    public void Toggle_mute_changes_nothing_when_the_state_cannot_be_read()
    {
        var volume = new FakeVolumeControl { Muted = true, GetMuteResult = GenericFailure };
        _access.Devices[AudioRole.Console] = volume;

        AudioEndpointResult result = NewControl().ToggleMute();

        Assert.Null(result.IsMuted);
        Assert.Contains("0x80004005", ProblemOf(result), StringComparison.Ordinal);
        Assert.Equal(0, volume.MuteWrites);
        Assert.True(volume.Muted);
    }

    // ------------------------------------------------------------------
    // Throttled diagnostics of the polled read
    // ------------------------------------------------------------------

    [Fact]
    public void A_read_that_keeps_failing_the_same_way_is_logged_once_per_interval_with_the_number_of_repeats()
    {
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;
        CoreAudioEndpointControl control = NewControl();

        for (int poll = 0; poll < 10; poll++)
        {
            Assert.Null(control.Read());
            _time.Now += TimeSpan.FromSeconds(2);
        }

        string first = Assert.Single(_log.Warnings);
        Assert.Contains("0x88890010", first, StringComparison.Ordinal);
        Assert.Contains("eConsole", first, StringComparison.Ordinal);

        _time.Now += CoreAudioEndpointControl.RepeatedFailureInterval;
        Assert.Null(control.Read());

        Assert.Equal(2, _log.Warnings.Count);
        Assert.Contains("9 more times", _log.Warnings[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_different_failure_is_logged_at_once()
    {
        CoreAudioEndpointControl control = NewControl();
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;
        control.Read();
        control.Read();

        _access.Errors.Clear();
        _access.Failure = new InvalidCastException("Unable to cast the COM object.");
        control.Read();
        control.Read();

        Assert.Equal(2, _log.Warnings.Count);
        Assert.Contains("0x88890010", _log.Warnings[0], StringComparison.Ordinal);
        Assert.Contains("InvalidCastException", _log.Warnings[1], StringComparison.Ordinal);
    }

    [Fact]
    public void The_first_success_after_a_failure_is_logged_and_a_new_failure_is_logged_again()
    {
        CoreAudioEndpointControl control = NewControl();
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;
        control.Read();

        _access.Errors.Clear();
        _access.Devices[AudioRole.Console] = new FakeVolumeControl();
        Assert.NotNull(control.Read());
        Assert.NotNull(control.Read());

        string recovered = Assert.Single(_log.Infos);
        Assert.Contains("works again", recovered, StringComparison.Ordinal);

        _access.Devices.Clear();
        _access.Errors[AudioRole.Console] = CoreAudioErrors.ServiceNotRunning;
        control.Read();

        Assert.Equal(2, _log.Warnings.Count);
    }

    [Fact]
    public void Hresults_are_written_with_eight_hex_digits()
    {
        Assert.Equal("0x80070490", CoreAudioErrors.Hex(CoreAudioErrors.NotFound));
        Assert.Equal("0x88890010", CoreAudioErrors.Hex(CoreAudioErrors.ServiceNotRunning));
        Assert.Equal("0x00000001", CoreAudioErrors.Hex(1));
    }

    // ------------------------------------------------------------------
    // The real Windows
    // ------------------------------------------------------------------

    [WindowsFact]
    public void The_real_endpoint_answers_without_throwing_and_a_failure_is_in_the_log()
    {
        var log = new RecordingLog();
        var control = new CoreAudioEndpointControl(log);

        AudioEndpointState? state = control.Read();

        if (state is { } audio)
        {
            Assert.InRange(audio.VolumePercent, 0, 100);
            Assert.Empty(log.Warnings);
        }
        else
        {
            // A build agent without a playback device: the failure is in the log with its HRESULT.
            Assert.Contains(log.Warnings, line => line.Contains("HRESULT 0x", StringComparison.Ordinal));
        }
    }
}
