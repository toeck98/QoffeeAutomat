using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.SessionHost.Media;

/// <summary>
/// The action <c>media.control</c> (PLAN.md S11, T716, D-055): the request goes to the current system media session, the one that the
/// volume flyout of Windows shows. The media keys (what <c>media.key</c> does) are pressed instead only when there is no session to ask
/// (<see cref="MediaCommandResult.NoSession"/>, for example a classic Win32 player without the system media transport controls) or when
/// the request could not be delivered (<see cref="MediaCommandResult.Failed"/>, or the source threw). A session that <b>refuses</b> the
/// request (<see cref="MediaCommandResult.Refused"/>, for example "next" in a browser tab whose page offers no next track) makes the run
/// fail with a message and no key is pressed: a key would reach the same program, or another one that nobody asked, and a success would
/// hide that nothing happened.
/// </summary>
/// <remarks>
/// Playing and pausing are idempotent: <c>play</c> on a track that plays and <c>pause</c> on one that does not is a success that changes
/// nothing, whatever the session answered, which a media player in Home Assistant relies on when it sends the same request twice. The
/// media keys only know a toggle, so the fallback for <c>play</c> and <c>pause</c> presses it when the state says that this does what was
/// asked; without any session <c>pause</c> presses nothing, because a toggle could start music.
/// </remarks>
public sealed class MediaController
{
    private readonly IMediaSessionSource _source;
    private readonly Action<string> _pressKey;
    private readonly ISessionHostLog _log;

    /// <summary>Creates the controller.</summary>
    /// <param name="source">The media session.</param>
    /// <param name="pressKey">Presses a media key by the names of <c>media.key</c> (<c>play_pause</c>, <c>next</c>, <c>previous</c>, <c>stop</c>); it may throw like <see cref="QoffeeAutomat.SessionHost.Actions.IDesktopNativeApi.SendMediaKey"/>.</param>
    /// <param name="log">The diagnostics log; null discards the diagnostics.</param>
    public MediaController(IMediaSessionSource source, Action<string> pressKey, ISessionHostLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pressKey);

        _source = source;
        _pressKey = pressKey;
        _log = log ?? NullSessionHostLog.Instance;
    }

    /// <summary>Carries the action out.</summary>
    /// <param name="action">One of <see cref="MediaControlSpec.Actions"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// Success; <see cref="ErrorCodes.InvalidVars"/> for an unknown action; exit code 1 without an error code (like every refusal of a
    /// built-in action of the session) when the session refused the request.
    /// </returns>
    public async ValueTask<ExecutionResult> ControlAsync(string? action, CancellationToken cancellationToken)
    {
        if (action is null || !MediaControlSpec.Actions.Contains(action))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "Action must be one of play, pause, play_pause, next, previous and stop.");
        }

        MediaCommandResult sent = await SendAsync(action, cancellationToken).ConfigureAwait(false);
        if (sent == MediaCommandResult.Accepted)
        {
            return Done("The request " + action + " was sent to the media session.");
        }

        MediaSessionReading? reading = ReadSession();
        MediaPlayback playback = reading?.Playback ?? MediaPlayback.Idle;
        if (action == MediaControlSpec.Play && playback == MediaPlayback.Playing)
        {
            return Done("The media session is already playing.");
        }

        if (action == MediaControlSpec.Pause && playback != MediaPlayback.Playing)
        {
            return Done("Nothing is playing.");
        }

        if (sent == MediaCommandResult.Refused)
        {
            string owner = MediaAppNames.From(reading?.AppId) is { } app ? "The media session of " + app : "The media session";
            string message = owner + " refused the request " + action + ": the program does not offer it right now (a browser tab, for example, offers next and previous only when its page handles them). No media key was pressed.";
            _log.Warning(message);
            return new ExecutionResult(1, string.Empty, message);
        }

        string key = KeyFor(action);
        _pressKey(key);
        return Done(sent == MediaCommandResult.NoSession
            ? "There is no media session; the media key " + key + " was pressed."
            : "The media session could not be reached; the media key " + key + " was pressed.");
    }

    /// <summary>The media key that does what the action asks; <c>play</c> and <c>pause</c> only get here when the toggle does what they ask.</summary>
    private static string KeyFor(string action)
    {
        return action switch
        {
            MediaControlSpec.Next => "next",
            MediaControlSpec.Previous => "previous",
            MediaControlSpec.Stop => "stop",
            _ => "play_pause",
        };
    }

    private static ExecutionResult Done(string message) => new(0, message, string.Empty);

    private async ValueTask<MediaCommandResult> SendAsync(string action, CancellationToken cancellationToken)
    {
#pragma warning disable CA1031 // A source that throws could not deliver the request; the media keys take over.
        try
        {
            return await _source.SendAsync(action, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _log.Warning("The request " + action + " could not be sent to the media session (" + exception.GetType().Name + ": " + exception.Message + "); the media key is used instead.");
            return MediaCommandResult.Failed;
        }
#pragma warning restore CA1031
    }

    private MediaSessionReading? ReadSession()
    {
#pragma warning disable CA1031 // A source that fails tells nothing; the fallback then acts as if nothing played.
        try
        {
            return _source.Read();
        }
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }
}
