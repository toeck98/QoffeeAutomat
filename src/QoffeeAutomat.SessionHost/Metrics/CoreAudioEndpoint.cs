using System.Globalization;
using QoffeeAutomat.SessionHost.Actions;
using QoffeeAutomat.SessionHost.Audio;
using static QoffeeAutomat.SessionHost.Audio.CoreAudioInterop;

namespace QoffeeAutomat.SessionHost.Metrics;

/// <summary>The state of the default playback device.</summary>
/// <param name="VolumePercent">The master volume, 0 to 100.</param>
/// <param name="IsMuted">Whether the device is muted.</param>
public readonly record struct AudioEndpointState(double VolumePercent, bool IsMuted);

/// <summary>The outcome of a change of the default playback device (<c>audio.set_volume</c>, <c>audio.set_mute</c>, <c>audio.toggle_mute</c>).</summary>
/// <param name="Problem">Null when the change was made; otherwise why not, in words for the user, with the HRESULT (<see cref="CoreAudioErrors.Describe"/>).</param>
/// <param name="IsMuted">The mute state after the change when the change sets it (mute and toggle); otherwise null.</param>
public readonly record struct AudioEndpointResult(string? Problem, bool? IsMuted = null)
{
    /// <summary>Whether the change was made.</summary>
    public bool Succeeded => Problem is null;

    /// <summary>A change that was made.</summary>
    /// <param name="isMuted">The mute state after the change, when it is known.</param>
    /// <returns>The outcome.</returns>
    public static AudioEndpointResult Done(bool? isMuted = null) => new(null, isMuted);

    /// <summary>A change that failed.</summary>
    /// <param name="problem">Why, in words for the user.</param>
    /// <returns>The outcome.</returns>
    public static AudioEndpointResult Failed(string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        return new(problem);
    }
}

/// <summary>The HRESULTs of Core Audio that get a message of their own, and the messages (PLAN.md S11, D-055).</summary>
public static class CoreAudioErrors
{
    /// <summary><c>E_NOTFOUND</c> (<c>HRESULT_FROM_WIN32(ERROR_NOT_FOUND)</c>): the role has no default playback device.</summary>
    public const int NotFound = unchecked((int)0x80070490);

    /// <summary><c>AUDCLNT_E_SERVICE_NOT_RUNNING</c>: the Windows audio service (Audiosrv) is not running.</summary>
    public const int ServiceNotRunning = unchecked((int)0x88890010);

    /// <summary><c>E_NOINTERFACE</c>: the device did not hand out the volume interface.</summary>
    public const int NoInterface = unchecked((int)0x80004002);

    /// <summary>Writes an HRESULT the way Windows documents it.</summary>
    /// <param name="hresult">The HRESULT.</param>
    /// <returns>For example <c>0x80070490</c>.</returns>
    public static string Hex(int hresult) => "0x" + hresult.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>The message of a failed audio action for the user.</summary>
    /// <param name="hresult">The HRESULT of the failure.</param>
    /// <param name="exceptionType">The type of the exception that carried it, or null when a call returned it.</param>
    /// <param name="detail">The message of the exception, or null.</param>
    /// <returns>A sentence that names the cause and the HRESULT.</returns>
    public static string Describe(int hresult, string? exceptionType = null, string? detail = null)
    {
        return hresult switch
        {
            NotFound => "There is no default audio playback device (E_NOTFOUND, " + Hex(hresult) + ").",
            ServiceNotRunning => "The Windows audio service (Audiosrv) is not running (AUDCLNT_E_SERVICE_NOT_RUNNING, " + Hex(hresult) + ").",
            _ => "The default audio playback device could not be used: error " + Hex(hresult) + Cause(exceptionType, detail) + ".",
        };
    }

    private static string Cause(string? exceptionType, string? detail)
    {
        if (exceptionType is null)
        {
            return string.Empty;
        }

        return string.IsNullOrWhiteSpace(detail) ? " (" + exceptionType + ")" : " (" + exceptionType + ": " + detail.Trim() + ")";
    }
}

/// <summary>The master volume interface of one endpoint as <see cref="ICoreAudioEndpointAccess"/> hands it out; every method returns an HRESULT.</summary>
public interface IAudioVolumeControl
{
    /// <summary>Reads the master volume.</summary>
    /// <param name="level">The volume from 0 to 1.</param>
    /// <returns>The HRESULT; negative for a failure.</returns>
    int GetMasterVolumeLevelScalar(out float level);

    /// <summary>Sets the master volume.</summary>
    /// <param name="level">The volume from 0 to 1.</param>
    /// <returns>The HRESULT; negative for a failure.</returns>
    int SetMasterVolumeLevelScalar(float level);

    /// <summary>Reads the mute state.</summary>
    /// <param name="muted">Whether the endpoint is muted.</param>
    /// <returns>The HRESULT; negative for a failure.</returns>
    int GetMute(out bool muted);

    /// <summary>Sets the mute state.</summary>
    /// <param name="muted">True to mute.</param>
    /// <returns>The HRESULT; negative for a failure.</returns>
    int SetMute(bool muted);
}

/// <summary>
/// The Core Audio calls behind <see cref="CoreAudioEndpointControl"/>: the seam that lets the tests cover the role fallback, the
/// diagnostics and toggling without an audio device. The real implementation is <see cref="NativeCoreAudioEndpointAccess"/>.
/// </summary>
public interface ICoreAudioEndpointAccess
{
    /// <summary>Opens the master volume of the default playback device of a role, runs the operation on it and releases everything.</summary>
    /// <param name="role">The role whose default device is used.</param>
    /// <param name="operation">Works with the volume and returns an HRESULT, negative for a failure.</param>
    /// <returns>
    /// The HRESULT of finding or opening the device when that failed (<see cref="CoreAudioErrors.NotFound"/> when the role has no
    /// default device), otherwise the one of the operation.
    /// </returns>
    /// <remarks>A broken audio stack may also throw (<see cref="System.Runtime.InteropServices.COMException"/>, <see cref="InvalidCastException"/>, ...).</remarks>
    int Use(AudioRole role, Func<IAudioVolumeControl, int> operation);
}

/// <summary>
/// The <see cref="ICoreAudioEndpointAccess"/> of Windows (<c>IMMDeviceEnumerator</c>, <c>IMMDevice</c>, <c>IAudioEndpointVolume</c>; PLAN.md
/// S06, S11, T305, T306). The volume interface is marshalled as itself (no <c>IUnknown</c> plus a cast), every call holds the Core Audio lock
/// of the process (<see cref="CoreAudioInterop.Gate"/>), so that a release on one thread cannot pull a shared wrapper away from another,
/// and every COM object is released before the lock is given back. Verified on a Windows desktop; the logic above it is tested with a fake.
/// </summary>
public sealed class NativeCoreAudioEndpointAccess : ICoreAudioEndpointAccess
{
    /// <summary>The shared instance; the class has no state of its own.</summary>
    public static NativeCoreAudioEndpointAccess Instance { get; } = new();

    /// <inheritdoc />
    public int Use(AudioRole role, Func<IAudioVolumeControl, int> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        lock (Gate)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? volume = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorComObject();
                int result = enumerator.GetDefaultAudioEndpoint(RenderFlow, RoleOf(role), out device);
                if (result < 0)
                {
                    return result;
                }

                if (device is null)
                {
                    return CoreAudioErrors.NotFound;
                }

                Guid iid = EndpointVolumeId;
                result = device.Activate(ref iid, ClassContextAll, IntPtr.Zero, out volume);
                if (result < 0)
                {
                    return result;
                }

                return volume is null ? CoreAudioErrors.NoInterface : operation(new VolumeControl(volume));
            }
            finally
            {
                Release(volume);
                Release(device);
                Release(enumerator);
            }
        }
    }

    /// <summary><see cref="IAudioEndpointVolume"/> behind <see cref="IAudioVolumeControl"/>; valid only inside <see cref="Use"/>.</summary>
    private sealed class VolumeControl : IAudioVolumeControl
    {
        private readonly IAudioEndpointVolume _volume;

        public VolumeControl(IAudioEndpointVolume volume)
        {
            _volume = volume;
        }

        public int GetMasterVolumeLevelScalar(out float level) => _volume.GetMasterVolumeLevelScalar(out level);

        public int SetMasterVolumeLevelScalar(float level)
        {
            Guid eventContext = Guid.Empty;
            return _volume.SetMasterVolumeLevelScalar(level, ref eventContext);
        }

        public int GetMute(out bool muted) => _volume.GetMute(out muted);

        public int SetMute(bool muted)
        {
            Guid eventContext = Guid.Empty;
            return _volume.SetMute(muted, ref eventContext);
        }
    }
}

/// <summary>
/// The master volume and mute state of the default playback device (PLAN.md S06, S11, T305, T306, D-055): the metrics
/// <c>audio.volume</c> and <c>audio.muted</c> and the actions <c>audio.set_volume</c>, <c>audio.set_mute</c> and <c>audio.toggle_mute</c>.
/// </summary>
/// <remarks>
/// <para>
/// The device is the default device of the role <c>eConsole</c>, the one that the Sound settings show as the default and that the
/// metric <c>audio.output_device</c> reports (<see cref="WindowsAudioEndpointCatalog"/>). Only when that role has no device
/// (<see cref="CoreAudioErrors.NotFound"/>) is the role <c>eMultimedia</c> tried.
/// </para>
/// <para>
/// Nothing fails silently: a read that fails is logged as a warning with the HRESULT, the role, the type of the exception and its
/// message, but the same failure (HRESULT, exception type and role) only once per <see cref="RepeatedFailureInterval"/>, because the
/// metrics are polled every two seconds. The first success after a failure is logged as information. A failed change is logged every
/// time and its result names the cause (<see cref="CoreAudioErrors.Describe"/>). No method throws for a problem of the audio stack.
/// </para>
/// </remarks>
public sealed class CoreAudioEndpointControl : IAudioEndpoint
{
    /// <summary>How long a read failure that stays the same is kept out of the log after it was written.</summary>
    public static readonly TimeSpan RepeatedFailureInterval = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly ICoreAudioEndpointAccess _access;
    private readonly ISessionHostLog _log;
    private readonly TimeProvider _time;
    private string? _readFailure;
    private DateTimeOffset _readFailureLoggedAt;
    private int _readFailureRepeats;
    private bool _failing;

    // The role of the last success; it starts as AudioRole.Console (the default value), the role that is always tried first.
    private AudioRole _role;

    /// <summary>Creates the control.</summary>
    /// <param name="log">The diagnostics log; null discards the diagnostics.</param>
    /// <param name="access">The Core Audio calls; null uses <see cref="NativeCoreAudioEndpointAccess"/>.</param>
    /// <param name="time">The clock of the log throttle; null uses the system clock.</param>
    public CoreAudioEndpointControl(ISessionHostLog? log = null, ICoreAudioEndpointAccess? access = null, TimeProvider? time = null)
    {
        _log = log ?? NullSessionHostLog.Instance;
        _access = access ?? NativeCoreAudioEndpointAccess.Instance;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AudioEndpointState? Read()
    {
        AudioEndpointState state = default;
        Outcome outcome = Run(volume =>
        {
            int result = volume.GetMasterVolumeLevelScalar(out float scalar);
            if (result < 0)
            {
                return result;
            }

            result = volume.GetMute(out bool muted);
            if (result < 0)
            {
                return result;
            }

            state = new AudioEndpointState(Math.Clamp(Math.Round(scalar * 100.0, 1), 0, 100), muted);
            return 0;
        });

        if (outcome.Succeeded)
        {
            NoteSuccess(outcome.Role);
            return state;
        }

        NoteReadFailure(outcome);
        return null;
    }

    /// <inheritdoc />
    public AudioEndpointResult SetVolume(double percent)
    {
        float scalar = (float)(Math.Clamp(percent, 0, 100) / 100.0);
        return Finish("Setting the volume", Run(volume => volume.SetMasterVolumeLevelScalar(scalar)), null);
    }

    /// <inheritdoc />
    public AudioEndpointResult SetMute(bool muted)
    {
        return Finish(muted ? "Muting" : "Unmuting", Run(volume => volume.SetMute(muted)), muted);
    }

    /// <inheritdoc />
    public AudioEndpointResult ToggleMute()
    {
        // Read and write in one opening of the device, under the Core Audio lock, so nothing can change the state in between.
        bool after = false;
        Outcome outcome = Run(volume =>
        {
            int result = volume.GetMute(out bool muted);
            if (result < 0)
            {
                return result;
            }

            result = volume.SetMute(!muted);
            if (result < 0)
            {
                return result;
            }

            after = !muted;
            return 0;
        });
        return Finish("Toggling mute", outcome, after);
    }

    private static string Diagnose(Outcome outcome)
    {
        string text = "role " + RoleName(outcome.Role) + ", HRESULT " + CoreAudioErrors.Hex(outcome.HResult);
        if (outcome.ExceptionType is not null)
        {
            text += ", " + outcome.ExceptionType + (string.IsNullOrWhiteSpace(outcome.Detail) ? string.Empty : ": " + outcome.Detail.Trim());
        }

        return outcome.FellBack ? text + "; the role " + RoleName(AudioRole.Console) + " has no default device" : text;
    }

    /// <summary>Runs the operation on the device of <c>eConsole</c>, and on the one of <c>eMultimedia</c> when <c>eConsole</c> has none.</summary>
    private Outcome Run(Func<IAudioVolumeControl, int> operation)
    {
        bool reached = false;
        Outcome first = Attempt(
            AudioRole.Console,
            volume =>
            {
                reached = true;
                return operation(volume);
            },
            fellBack: false);

        // Only a device that was not found is looked for in the other role; an operation that ran is never repeated.
        if (first.Succeeded || reached || first.HResult != CoreAudioErrors.NotFound)
        {
            return first;
        }

        return Attempt(AudioRole.Multimedia, operation, fellBack: true);
    }

    private Outcome Attempt(AudioRole role, Func<IAudioVolumeControl, int> operation, bool fellBack)
    {
#pragma warning disable CA1031 // Whatever is wrong with the audio stack becomes a diagnosis with its HRESULT; the metrics and the actions never throw for it.
        try
        {
            return new Outcome(_access.Use(role, operation), role, null, null, fellBack);
        }
        catch (Exception exception)
        {
            return new Outcome(exception.HResult, role, exception.GetType().Name, exception.Message, fellBack);
        }
#pragma warning restore CA1031
    }

    private AudioEndpointResult Finish(string operation, Outcome outcome, bool? muted)
    {
        if (outcome.Succeeded)
        {
            NoteSuccess(outcome.Role);
            return AudioEndpointResult.Done(muted);
        }

        lock (_gate)
        {
            _failing = true;
        }

        _log.Warning(operation + " on the default playback device failed (" + Diagnose(outcome) + ").");
        return AudioEndpointResult.Failed(CoreAudioErrors.Describe(outcome.HResult, outcome.ExceptionType, outcome.Detail));
    }

    private void NoteSuccess(AudioRole role)
    {
        string? message = null;
        lock (_gate)
        {
            if (_failing)
            {
                message = "The default playback device works again (role " + RoleName(role) + ").";
            }
            else if (role != _role)
            {
                message = "The default playback device is now used through the role " + RoleName(role) + ".";
            }

            _failing = false;
            _readFailure = null;
            _readFailureRepeats = 0;
            _role = role;
        }

        if (message is not null)
        {
            _log.Info(message);
        }
    }

    private void NoteReadFailure(Outcome outcome)
    {
        string key = string.Join('|', CoreAudioErrors.Hex(outcome.HResult), outcome.ExceptionType ?? string.Empty, RoleName(outcome.Role));
        DateTimeOffset now = _time.GetUtcNow();
        string? message = null;
        lock (_gate)
        {
            _failing = true;
            bool same = string.Equals(key, _readFailure, StringComparison.Ordinal);
            if (same && now - _readFailureLoggedAt < RepeatedFailureInterval)
            {
                _readFailureRepeats++;
            }
            else
            {
                string repeats = same && _readFailureRepeats > 0
                    ? "; it happened " + _readFailureRepeats.ToString(CultureInfo.InvariantCulture) + " more times since it was last logged"
                    : string.Empty;
                message = "Reading the default playback device failed (" + Diagnose(outcome) + ")" + repeats + ". The volume metrics are unavailable until it works again.";
                _readFailure = key;
                _readFailureLoggedAt = now;
                _readFailureRepeats = 0;
            }
        }

        if (message is not null)
        {
            _log.Warning(message);
        }
    }

    /// <summary>One call through <see cref="ICoreAudioEndpointAccess"/>.</summary>
    /// <param name="HResult">The HRESULT that the call returned, or the one of the exception it threw.</param>
    /// <param name="Role">The role that was used.</param>
    /// <param name="ExceptionType">The type of the exception, or null when the call returned.</param>
    /// <param name="Detail">The message of the exception, or null.</param>
    /// <param name="FellBack">True when the role is <c>eMultimedia</c> because <c>eConsole</c> had no device.</param>
    private readonly record struct Outcome(int HResult, AudioRole Role, string? ExceptionType, string? Detail, bool FellBack)
    {
        public bool Succeeded => HResult >= 0 && ExceptionType is null;
    }
}
