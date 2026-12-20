namespace QoffeeAutomat.Core.Platform;

/// <summary>What the tray icon of the SessionHost shows besides the global pause flag (PLAN.md S11, T310).</summary>
/// <param name="AgentName">The agent name.</param>
/// <param name="PairedClients">The number of paired link clients (Home Assistant instances); zero means not paired.</param>
/// <param name="ConnectedClients">The number of open QoffeeLink connections.</param>
/// <param name="ShowTrayIcon">False when the settings hide the icon.</param>
/// <param name="UiUrl">The loopback address of the UI; null when it is not known.</param>
/// <param name="UpdateAvailable">True when the last update check found a release that is newer than the running agent (T726).</param>
/// <param name="LatestVersion">The version of that release; null when none is known.</param>
/// <param name="CanInstallUpdate">Whether the agent can install an update itself (T726).</param>
public sealed record TrayStatus(
    string AgentName,
    int PairedClients,
    int ConnectedClients,
    bool ShowTrayIcon,
    string? UiUrl,
    bool UpdateAvailable = false,
    string? LatestVersion = null,
    bool CanInstallUpdate = false);

/// <summary>
/// What the menu entries Check for updates and Install update of the tray icon do (T726). The host of the agent implements it,
/// because it owns the update check and the updater; the Windows platform calls it after it has made sure that the request
/// comes from the active console session (and, for the installation, from an administrator).
/// </summary>
public interface ITrayUpdateActions
{
    /// <summary>Asks GitHub for the newest release now, whatever the settings say about automatic checks.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the answer is processed or the failure is logged.</returns>
    Task CheckForUpdatesAsync(CancellationToken cancellationToken);

    /// <summary>Installs the newest release: download, verify, start the installer.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the installer was started or the update was refused; the outcome is logged.</returns>
    Task InstallUpdateAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reports the state that the platform shows to the user in the tray icon. The host of the agent implements it, because it
/// knows the settings, the pairing and the link connections; the Windows platform sends the result to the SessionHost.
/// </summary>
public interface ITrayStatusSource
{
    /// <summary>Reads the current state.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The state.</returns>
    ValueTask<TrayStatus> GetAsync(CancellationToken cancellationToken);
}
