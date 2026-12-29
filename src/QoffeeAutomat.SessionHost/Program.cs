using System.Diagnostics;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Execution;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.SessionHost.Actions;
using QoffeeAutomat.SessionHost.Audio;
using QoffeeAutomat.SessionHost.Dialogs;
using QoffeeAutomat.SessionHost.Execution;
using QoffeeAutomat.SessionHost.Hotkeys;
using QoffeeAutomat.SessionHost.Ipc;
using QoffeeAutomat.SessionHost.Media;
using QoffeeAutomat.SessionHost.Metrics;
using QoffeeAutomat.SessionHost.Notifications;
using QoffeeAutomat.SessionHost.Tray;

namespace QoffeeAutomat.SessionHost;

/// <summary>
/// Entry point of the SessionHost (PLAN.md D-009, S11): a windowless program that the agent starts in every interactive
/// session with the token of the user. It connects to the agent over the named pipe, runs user-context commands and ends
/// when the agent says so. Diagnostics go to <c>%LOCALAPPDATA%\QoffeeAutomat\logs\sessionhost.log</c>.
/// </summary>
public static class Program
{
    /// <summary>Runs the SessionHost.</summary>
    /// <param name="args">The command line, see <see cref="SessionHostOptions"/>.</param>
    /// <returns>A <see cref="SessionHostExitCodes"/> value.</returns>
    public static async Task<int> Main(string[] args)
    {
        var log = new FileSessionHostLog(FileSessionHostLog.DefaultPath());

        int currentSession;
        using (Process current = Process.GetCurrentProcess())
        {
            currentSession = current.SessionId;
        }

        SessionHostOptions? options = SessionHostOptions.Parse(args, currentSession, AppContext.BaseDirectory, out string? error);
        if (options is null)
        {
            log.Warning("Wrong command line: " + error);
            return SessionHostExitCodes.Usage;
        }

        // One instance per session: the name is in the namespace of the session. Only its existence matters, so it is never owned.
        using var instance = new Mutex(initiallyOwned: false, @"Local\QoffeeAutomat.SessionHost", out bool isFirst);
        if (!isFirst)
        {
            log.Info("Another session helper already runs in this session.");
            return SessionHostExitCodes.AlreadyRunning;
        }

        var clientOptions = new SessionHostClientOptions
        {
            SessionId = options.SessionId,
            PipeName = options.PipeName,
            UserName = UserTokenInfo.CurrentUserName(),
            IsAdministrator = UserTokenInfo.IsAdministrator(),
            Version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.0.0",
        };

        // Notifications from Home Assistant (T702) and the system media session (T716). Both touch the Windows Runtime only when
        // they are used: a toast when one is shown, the media session when a media metric is subscribed or media.control runs.
        using var toasts = new WindowsToastPresenter(log);
        using var mediaSession = new WindowsMediaSessionSource(log);

        // The audio devices (T713): the metrics audio.output_device and audio.input_device with their options, and the actions that
        // set the default device. Windows is asked for device notifications only while the SessionHost is connected to the agent.
        AudioDeviceService audioDevices = AudioDeviceService.CreateNative(log);

        // The master volume (T305, T306, D-055): one instance serves the metrics audio.volume and audio.muted and the audio actions, so
        // a failing audio stack is logged once per cause and not once per poll.
        var masterVolume = new CoreAudioEndpointControl(log);
        var client = new SessionHostClient(
            clientOptions,
            new NativePipeServerVerifier(options.AgentImagePath),
            new ProcessRunner(),
            // The countdown dialog of the delayed power actions (T715): a window is made only when the agent asks for one.
            UserBuiltinActions.CreateNative(toasts, mediaSession, audioDevices, new WinFormsCountdownDialog(log), log, masterVolume),
            locator: null,
            time: null,
            log,
            new AudioDeviceMetricProbe(new MediaMetricProbe(new WindowsUserMetricProbe(masterVolume.Read), mediaSession), audioDevices),
            changes: audioDevices,
            // The monitor topology for the display profiles (T727): the CCD API is called only when the agent asks.
            displays: new WindowsDisplayConfig(log),
            // G-Helper (T728): found and restarted with the rights of the user, only when the agent asks.
            ghelper: new GHelperController(new WindowsGHelperNative(log)));
        using var notifications = new NotificationCoordinator(client, toasts, log);

        log.Info($"Started in session {options.SessionId}.");

        // The tray icon (T310). It stays hidden until the agent says that it is wanted (settings: trayIcon), and a failure to
        // create it never stops the SessionHost: commands of the user's session matter more than the icon.
        NotifyIconShell? shell = null;
        TrayCoordinator? tray = null;
        try
        {
            shell = new NotifyIconShell(clientOptions.Version, log);
            tray = new TrayCoordinator(client, shell, log, clientOptions.IsAdministrator);
        }
        catch (InvalidOperationException exception)
        {
            log.Warning("Running without a tray icon: " + exception.Message);
        }

        // The global hotkeys (T708). They are registered when the agent sends the list; a failure to create the window only
        // means that there are no hotkeys, never that the SessionHost does not run.
        WindowsHotkeyApi? hotkeyApi = null;
        HotkeyManager? hotkeys = null;
        HotkeyCoordinator? hotkeyCoordinator = null;
        try
        {
            hotkeyApi = new WindowsHotkeyApi();
            hotkeys = new HotkeyManager(hotkeyApi, log);
            hotkeyCoordinator = new HotkeyCoordinator(client, hotkeys, log);
        }
        catch (InvalidOperationException exception)
        {
            log.Warning("Running without global hotkeys: " + exception.Message);
        }

        try
        {
            using var cancellation = new CancellationTokenSource();
            int exitCode = await client.RunAsync(cancellation.Token).ConfigureAwait(false);
            log.Info($"Ended with exit code {exitCode}.");
            return exitCode;
        }
        finally
        {
            // The icon disappears with the SessionHost, and so do the hotkeys.
            hotkeyCoordinator?.Dispose();
            hotkeys?.Dispose();
            hotkeyApi?.Dispose();
            tray?.Dispose();
            shell?.Dispose();
        }
    }
}
