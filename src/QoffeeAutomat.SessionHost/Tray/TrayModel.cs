using QoffeeAutomat.Contracts.Session;

namespace QoffeeAutomat.SessionHost.Tray;

/// <summary>The look of the tray icon (PLAN.md S11, T310).</summary>
public enum TrayIconState
{
    /// <summary>The agent cannot be reached.</summary>
    Disconnected,

    /// <summary>The agent is not paired with a Home Assistant instance.</summary>
    NotPaired,

    /// <summary>The agent is paired and the commands are enabled.</summary>
    Connected,

    /// <summary>The global pause flag is set: every run is rejected with <c>paused</c>.</summary>
    Paused,
}

/// <summary>What the tray icon shows and which menu entries work; the shell applies it without further thought.</summary>
/// <param name="Visible">Whether the icon is in the notification area at all.</param>
/// <param name="Icon">The look of the icon.</param>
/// <param name="Tooltip">The tooltip: agent name and link status.</param>
/// <param name="AgentName">The agent name, for the About box.</param>
/// <param name="UiUri">The loopback address that Open UI opens; null when none is known.</param>
/// <param name="CanOpenUi">Whether the entry Open UI works.</param>
/// <param name="CanPause">Whether the entry Pause commands works.</param>
/// <param name="CanResume">Whether the entry Resume commands works.</param>
/// <param name="HasUpdateBadge">Whether the icon carries the update badge: the agent knows a release that is newer than itself (T726).</param>
/// <param name="LatestVersion">The version of that release, for the menu entry Install update; null when none is known or none is offered.</param>
/// <param name="CanCheckForUpdates">Whether the entry Check for updates works (the agent is reachable).</param>
/// <param name="CanInstallUpdate">Whether the entry Install update vX.Y.Z is offered and works.</param>
public sealed record TrayView(
    bool Visible,
    TrayIconState Icon,
    string Tooltip,
    string AgentName,
    Uri? UiUri,
    bool CanOpenUi,
    bool CanPause,
    bool CanResume,
    bool HasUpdateBadge = false,
    string? LatestVersion = null,
    bool CanCheckForUpdates = false,
    bool CanInstallUpdate = false)
{
    /// <summary>No icon at all.</summary>
    public static TrayView Hidden { get; } = new(false, TrayIconState.Disconnected, string.Empty, string.Empty, null, false, false, false);
}

/// <summary>
/// Decides what the tray icon shows from what the agent reported and whether the pipe is connected. It is a pure function,
/// so every state can be tested without a desktop.
/// </summary>
public static class TrayPresenter
{
    /// <summary>The longest tooltip that a notification icon accepts.</summary>
    public const int MaxTooltipLength = 127;

    /// <summary>Derives the view.</summary>
    /// <param name="state">The last <c>tray_state</c> of the agent; null before the first one arrived.</param>
    /// <param name="connected">Whether the pipe to the agent is connected right now.</param>
    /// <param name="canInstallUpdates">
    /// Whether the user may install updates (an administrator, T726). The agent decides again when the request arrives; this only keeps
    /// the menu entry away from a user who would be refused.
    /// </param>
    /// <returns>
    /// Hidden until the agent said that the icon is wanted (a hidden icon never flashes up at logon) and when the setting
    /// <c>trayIcon</c> is off. The pause wins over the pairing, the pairing over the plain connected state. A newer release adds the
    /// update badge and a hint to the tooltip, and offers the menu entry Install update.
    /// </returns>
    public static TrayView Present(SessionTrayStateMessage? state, bool connected, bool canInstallUpdates = true)
    {
        if (state is null || !state.ShowTrayIcon)
        {
            return TrayView.Hidden;
        }

        string name = string.IsNullOrWhiteSpace(state.AgentName) ? "QoffeeAutomat" : state.AgentName;
        Uri? ui = ParseUiUrl(state.UiUrl);

        if (!connected)
        {
            // The last known name stays; the menu has nothing to offer while the agent is away.
            return new TrayView(true, TrayIconState.Disconnected, Tooltip(name + ": agent not reachable"), name, ui, false, false, false);
        }

        string link = state.ConnectedClients > 0
            ? "connected to Home Assistant"
            : state.PairedClients > 0
                ? "paired, Home Assistant not connected"
                : "not paired with Home Assistant";
        TrayIconState icon = state.Paused
            ? TrayIconState.Paused
            : state.PairedClients > 0 ? TrayIconState.Connected : TrayIconState.NotPaired;
        string text = name + ": " + link + (state.Paused ? " - commands paused" : string.Empty);

        // An update that is announced without a usable version number is not offered: the menu entry names the version.
        string? version = state.UpdateAvailable ? CleanVersion(state.LatestVersion) : null;
        bool update = version is not null;
        string hint = update ? " - update v" + version + " available" : string.Empty;

        return new TrayView(
            true,
            icon,
            Tooltip(text, hint),
            name,
            ui,
            CanOpenUi: ui is not null,
            CanPause: !state.Paused,
            CanResume: state.Paused,
            HasUpdateBadge: update,
            LatestVersion: version,
            CanCheckForUpdates: true,
            CanInstallUpdate: update && state.CanInstallUpdate && canInstallUpdates);
    }

    /// <summary>
    /// Makes the version from the agent fit the menu and the tooltip: without a leading <c>v</c>, at most 32 characters, and only the
    /// characters that a semantic version has. The text comes from the agent, but it ends up in a menu entry and a tooltip.
    /// </summary>
    /// <param name="version">The version from <c>tray_state</c>.</param>
    /// <returns>The version; null when nothing usable is left.</returns>
    public static string? CleanVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        string trimmed = version.Trim();
        if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V') && char.IsAsciiDigit(trimmed[1]))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length > 32 || !trimmed.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '+'))
        {
            return null;
        }

        return trimmed;
    }

    /// <summary>
    /// Accepts only a plain http address on this computer. The address comes from the agent, but a menu entry that opens
    /// whatever it is told to would be a way to open anything in the user's browser.
    /// </summary>
    /// <param name="url">The address from <c>tray_state</c>.</param>
    /// <returns>The address; null when it is absent or not a loopback http address.</returns>
    public static Uri? ParseUiUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttp
            || !uri.IsLoopback
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        return uri;
    }

    /// <summary>The path on the agent that turns a one-time login token into a session and redirects to the UI (T711).</summary>
    public const string OneTimeLoginPath = "api/v1/auth/one-time";

    /// <summary>
    /// Builds the address that Open UI opens for an administrator: the loopback address of the UI plus the one-time login
    /// token. The token is escaped; the agent accepts it once, for 30 seconds, from loopback only.
    /// </summary>
    /// <param name="ui">The loopback address of the UI, as <see cref="ParseUiUrl"/> returned it.</param>
    /// <param name="token">The token from the agent.</param>
    /// <returns>The address to open.</returns>
    public static Uri BuildLoginUri(Uri ui, string token)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentException.ThrowIfNullOrEmpty(token);

        return new Uri(ui, OneTimeLoginPath + "?token=" + Uri.EscapeDataString(token));
    }

    private static string Tooltip(string text, string hint = "")
    {
        if (text.Length + hint.Length <= MaxTooltipLength)
        {
            return text + hint;
        }

        // The hint (the update) stays whole; the agent name and the link status give way.
        int room = MaxTooltipLength - hint.Length - 3;
        return room > 0
            ? string.Concat(text.AsSpan(0, room), "...", hint)
            : string.Concat((text + hint).AsSpan(0, MaxTooltipLength - 3), "...");
    }
}
