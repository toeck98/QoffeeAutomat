using System.Globalization;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Pages.Settings;

/// <summary>
/// The settings page (PLAN.md T407). It edits a draft of the agent settings and saves it against the revision it read. A change of
/// a port or of the remote UI switch only takes effect after a restart, so the page says so and offers to restart the agent. The
/// password is changed with its own form, which asks for the current password.
/// </summary>
public partial class SettingsPage
{
    private static readonly string[] LogLevels = ["trace", "debug", "information", "warning", "error", "critical"];

    private AgentSettingsDocument? _settings;
    private ApiException? _loadError;
    private ApiException? _actionError;
    private string _actionFailure = string.Empty;
    private string? _notice;
    private bool _loading = true;
    private bool _saving;
    private bool _restartRequired;
    private bool _restarting;

    private string _name = string.Empty;
    private int _uiPort = AgentSettingsDefaults.UiPort;
    private int _linkPort = AgentSettingsDefaults.LinkPort;
    private bool _remoteUi;
    private bool _trayIcon = true;
    private string _logLevel = "information";
    private int? _runHistoryDays;
    private int? _auditLogDays;
    private List<HotkeyRow> _hotkeys = [];
    private HotkeyStatusResponse? _hotkeyStatus;
    private bool _hardwareSensors;
    private bool _updateCheck = true;
    private bool _updateCheckOnStart = true;
    private bool _updateAutoInstall;
    private string? _ghelperExe;
    private string? _ghelperConfig;
    private UpdateStatusResponse? _updateStatus;
    private bool _checkingUpdates;
    private bool _installingUpdate;
    private bool _updateInstallStarted;
    private string? _updateInstallNotice;
    private ApiException? _updateInstallError;
    private HardwareSensorStatus? _hardwareStatus;

    private readonly List<MetricInfo> _privacyMetrics = [];
    private readonly Dictionary<string, bool> _privacyPending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _privacyVersions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _privacyBusy = new(StringComparer.Ordinal);
    private ApiException? _privacyError;
    private string _privacyFailure = string.Empty;

    private string? _currentPassword;
    private string? _newPassword;
    private string? _repeatPassword;
    private bool _changingPassword;
    private ApiException? _passwordError;
    private string? _passwordFailure;
    private string? _passwordNotice;

    /// <summary>One line of the hotkey editor; a draft until it is saved with the settings.</summary>
    private sealed class HotkeyRow
    {
        public string Name { get; set; } = string.Empty;

        public string Keys { get; set; } = string.Empty;

        public bool Enabled { get; set; } = true;
    }

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private SessionState Session { get; set; } = null!;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
        await LoadHotkeyStatusAsync();
        await LoadHardwareStatusAsync();
        await LoadUpdateStatusAsync();
        await LoadPrivacyMetricsAsync();
        _loading = false;
    }

    private async Task ReloadAsync()
    {
        _loading = true;
        await LoadAsync();
        await LoadHotkeyStatusAsync();
        await LoadHardwareStatusAsync();
        await LoadUpdateStatusAsync();
        await LoadPrivacyMetricsAsync();
        _loading = false;
    }

    /// <summary>Loads the privacy-sensitive built-in metrics (D-049) so the owner can opt in right on the settings page.</summary>
    private async Task LoadPrivacyMetricsAsync()
    {
        try
        {
            MetricList list = await Api.GetMetricsAsync();
            _privacyError = null;
            _privacyMetrics.Clear();
            foreach (string id in PrivacyMetrics.Ids)
            {
                MetricInfo? metric = list.Metrics.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
                if (metric is not null)
                {
                    _privacyMetrics.Add(metric);
                }
            }
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _privacyError = exception;
            _privacyFailure = L["Settings.Privacy.LoadFailed"];
        }
    }

    private bool IsPrivacyOptedIn(MetricInfo metric)
    {
        return _privacyPending.TryGetValue(metric.Id, out bool pending)
            ? pending
            : metric.Enabled && metric.ExposeToHa;
    }

    private string PrivacyKey(MetricInfo metric)
    {
        return "privacy-" + metric.Id + "-" + _privacyVersions.GetValueOrDefault(metric.Id).ToString(CultureInfo.InvariantCulture);
    }

    private string PrivacyLabel(MetricInfo metric) => L.Find("Settings.Privacy.Metric." + metric.Id) ?? metric.Name;

    private string PrivacyHelp(MetricInfo metric) => L.Find("Settings.Privacy.Metric." + metric.Id + ".Help") ?? metric.Id;

    private async Task SetPrivacyMetricAsync(MetricInfo metric, bool enabled)
    {
        if (!_privacyBusy.Add(metric.Id))
        {
            return;
        }

        _privacyError = null;
        _privacyPending[metric.Id] = enabled;
        var change = new MetricOverride(
            Enabled: enabled,
            ExposeToHa: enabled,
            IntervalSeconds: metric.IntervalSeconds,
            Deadband: metric.Deadband);
        try
        {
            await Api.PutMetricOverrideAsync(metric.Id, change);
            int index = _privacyMetrics.FindIndex(existing => string.Equals(existing.Id, metric.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                _privacyMetrics[index] = _privacyMetrics[index] with
                {
                    Enabled = enabled,
                    ExposeToHa = enabled,
                };
            }
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _privacyError = exception;
            _privacyFailure = L.Format("Metrics.SaveFailed", PrivacyLabel(metric));
        }
        finally
        {
            _privacyPending.Remove(metric.Id);
            _privacyBusy.Remove(metric.Id);
            _privacyVersions[metric.Id] = _privacyVersions.GetValueOrDefault(metric.Id) + 1;
        }
    }

    private async Task LoadUpdateStatusAsync()
    {
        try
        {
            _updateStatus = await Api.GetUpdateStatusAsync();
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException)
        {
            _updateStatus = null;
        }
    }

    private async Task CheckForUpdatesNowAsync()
    {
        if (_checkingUpdates)
        {
            return;
        }

        _checkingUpdates = true;
        try
        {
            _updateStatus = await Api.CheckForUpdatesAsync();
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            string installed = _updateStatus?.InstalledVersion ?? string.Empty;
            _updateStatus = new UpdateStatusResponse(true, installed, Error: exception.Message);
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    /// <summary>Downloads and installs the release that the last check found; the agent restarts when the installer replaces its files.</summary>
    private async Task InstallUpdateNowAsync()
    {
        if (_installingUpdate || _updateInstallStarted)
        {
            return;
        }

        _installingUpdate = true;
        _updateInstallError = null;
        _updateInstallNotice = null;
        try
        {
            UpdateInstallResult result = await Api.InstallUpdateAsync();
            _updateInstallStarted = true;
            _updateInstallNotice = string.IsNullOrWhiteSpace(result.Message) ? L["Settings.Updates.InstallStarted"] : result.Message;
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception) when (exception.IsNetworkError)
        {
            // The agent went down while it answered, which is what an update that replaces its files looks like from here.
            _updateInstallStarted = true;
            _updateInstallNotice = L["Settings.Updates.InstallStarted"];
        }
        catch (ApiException exception)
        {
            _updateInstallError = exception;
        }
        finally
        {
            _installingUpdate = false;
        }
    }

    private async Task ReloadHardwareStatusAsync()
    {
        await LoadHardwareStatusAsync();
    }

    /// <summary>Asks what became of the hardware sensors. Failing to ask is not an error of the page: the setting can be edited without it.</summary>
    private async Task LoadHardwareStatusAsync()
    {
        try
        {
            _hardwareStatus = await Api.GetHardwareSensorStatusAsync();
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException)
        {
            _hardwareStatus = null;
        }
    }

    private Severity HardwareSeverity()
    {
        return _hardwareStatus?.State switch
        {
            HardwareSensorStates.Running => Severity.Success,
            HardwareSensorStates.DriverMissing or HardwareSensorStates.Failed => Severity.Warning,
            _ => Severity.Info,
        };
    }

    private async Task ReloadHotkeyStatusAsync()
    {
        await LoadHotkeyStatusAsync();
    }

    /// <summary>Asks which hotkeys Windows accepted. Failing to ask is not an error of the page: the settings can be edited without it.</summary>
    private async Task LoadHotkeyStatusAsync()
    {
        try
        {
            _hotkeyStatus = await Api.GetHotkeyStatusAsync();
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException)
        {
            _hotkeyStatus = null;
        }
    }

    private void AddHotkey()
    {
        _hotkeys.Add(new HotkeyRow());
    }

    private void RemoveHotkey(HotkeyRow row)
    {
        _hotkeys.Remove(row);
    }

    /// <summary>What the agent said about a hotkey of the saved settings; null for a new or edited one, or when nothing was reported.</summary>
    private HotkeyStatusEntry? StatusOf(HotkeyRow row)
    {
        HotkeyStatusEntry? entry = _hotkeyStatus?.Hotkeys.FirstOrDefault(candidate => string.Equals(candidate.Name, row.Name, StringComparison.Ordinal));

        // A status describes the keys that were saved; once they are edited it no longer applies.
        return entry is not null && string.Equals(entry.Keys, row.Keys, StringComparison.Ordinal) ? entry : null;
    }

    /// <summary>The reason why the keys of a row cannot be saved; null when they are fine or still empty.</summary>
    private static string? KeysProblem(HotkeyRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Keys))
        {
            return null;
        }

        return HotkeyGesture.TryParse(row.Keys, out _, out string? problem) ? null : problem;
    }

    private async Task LoadAsync()
    {
        try
        {
            AgentSettingsDocument settings = await Api.GetSettingsAsync();
            _loadError = null;
            Adopt(settings);
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _loadError = exception;
        }
    }

    /// <summary>Takes the saved settings as the new baseline and fills the form from them.</summary>
    private void Adopt(AgentSettingsDocument settings)
    {
        _settings = settings;
        _name = settings.Name;
        _uiPort = settings.EffectiveUiPort;
        _linkPort = settings.EffectiveLinkPort;
        _remoteUi = settings.RemoteUi ?? false;
        _trayIcon = settings.EffectiveTrayIcon;
        string level = settings.Logging?.Level?.ToLowerInvariant() ?? "information";
        _logLevel = Array.IndexOf(LogLevels, level) >= 0 ? level : "information";
        _runHistoryDays = settings.Retention?.RunHistoryDays;
        _auditLogDays = settings.Retention?.AuditLogDays;
        _hardwareSensors = settings.EffectiveHardwareSensorsEnabled;
        _updateCheck = settings.EffectiveUpdateCheck;
        _updateCheckOnStart = settings.EffectiveUpdateCheckOnStart;
        _updateAutoInstall = settings.EffectiveAutoInstallUpdates;
        _ghelperExe = settings.GHelper?.ExePath;
        _ghelperConfig = settings.GHelper?.ConfigPath;
        _hotkeys = [.. (settings.Hotkeys ?? []).Select(hotkey => new HotkeyRow { Name = hotkey.Name, Keys = hotkey.Keys, Enabled = hotkey.EffectiveEnabled })];
    }

    private async Task SaveAsync()
    {
        if (_settings is null || _saving)
        {
            return;
        }

        _saving = true;
        _actionError = null;
        _notice = null;
        AgentSettingsDocument previous = _settings;
        List<HotkeySettings>? hotkeys = _hotkeys.Count == 0
            ? null
            : _hotkeys.Select(row => new HotkeySettings(row.Name.Trim(), row.Keys.Trim(), row.Enabled ? null : false)).ToList();

        // The interval is not edited here; it stays as it is. Absent members mean "on, every 24 hours, also on startup, no automatic installation".
        var updates = new UpdateSettings(
            _updateCheck ? null : false,
            previous.Updates?.IntervalHours,
            _updateCheckOnStart ? null : false,
            _updateAutoInstall ? true : null);
        AgentSettingsDocument draft = previous with
        {
            Name = _name.Trim(),
            UiPort = _uiPort,
            LinkPort = _linkPort,
            RemoteUi = _remoteUi,
            TrayIcon = _trayIcon,
            Logging = new LoggingSettings(_logLevel),
            Retention = new RetentionSettings(_runHistoryDays, _auditLogDays),
            Hotkeys = hotkeys,
            HardwareSensors = _hardwareSensors ? new HardwareSensorSettings(true) : null,
            GHelper = GHelperPaths(),
            Updates = updates.Check is null && updates.IntervalHours is null && updates.CheckOnStart is null && updates.AutoInstall is null ? null : updates,
        };

        try
        {
            AgentSettingsDocument saved = await Api.PutSettingsAsync(draft);
            if (IsDisposed)
            {
                return;
            }

            // The listeners are bound when the agent starts, so these three only change at the next start.
            if (saved.EffectiveUiPort != previous.EffectiveUiPort
                || saved.EffectiveLinkPort != previous.EffectiveLinkPort
                || (saved.RemoteUi ?? false) != (previous.RemoteUi ?? false))
            {
                _restartRequired = true;
            }

            Adopt(saved);
            _notice = L["Settings.Saved"];

            // The SessionHost registers the new hotkeys right after the save; "Refresh" shows its answer.
            await LoadHotkeyStatusAsync();

            // Turning the sensors on opens the library in the background: the first answer may say "starting"; "Refresh status" shows the result.
            await LoadHardwareStatusAsync();
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _actionError = exception;
            _actionFailure = L["Settings.SaveFailed"];
            if (exception.StatusCode == 412)
            {
                // Somebody saved in the meantime; keep what was typed, but save against the current revision next time.
                await ReloadRevisionAsync(draft);
            }
        }
        finally
        {
            _saving = false;
        }
    }

    private GHelperPathSettings? GHelperPaths()
    {
        string? exe = string.IsNullOrWhiteSpace(_ghelperExe) ? null : _ghelperExe.Trim();
        string? config = string.IsNullOrWhiteSpace(_ghelperConfig) ? null : _ghelperConfig.Trim();
        return exe is null && config is null ? null : new GHelperPathSettings(exe, config);
    }

    private async Task ReloadRevisionAsync(AgentSettingsDocument draft)
    {
        try
        {
            AgentSettingsDocument current = await Api.GetSettingsAsync();
            _settings = current;
            _name = draft.Name;
        }
        catch (ApiException)
        {
            // The error above is the one to show; the next save fails the same way and says so.
        }
    }

    private async Task RestartAsync()
    {
        if (_restarting)
        {
            return;
        }

        _restarting = true;
        _actionError = null;
        _notice = null;
        try
        {
            await Api.RestartAgentAsync();
            _restartRequired = false;
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            _restarting = false;
            Session.MarkSignedOut();
        }
        catch (ApiException exception) when (exception.IsNetworkError)
        {
            // The agent went down before it finished the answer, which is what a restart looks like from here.
            _restartRequired = false;
        }
        catch (ApiException exception)
        {
            _restarting = false;
            _actionError = exception;
            _actionFailure = L["Settings.RestartFailed"];
        }
    }

    private async Task ChangePasswordAsync()
    {
        if (_changingPassword)
        {
            return;
        }

        _passwordError = null;
        _passwordFailure = null;
        _passwordNotice = null;
        if (string.IsNullOrEmpty(_currentPassword) || string.IsNullOrEmpty(_newPassword))
        {
            _passwordFailure = L["Settings.Password.Missing"];
            return;
        }

        if (!string.Equals(_newPassword, _repeatPassword, StringComparison.Ordinal))
        {
            _passwordFailure = L["Settings.Password.Mismatch"];
            return;
        }

        _changingPassword = true;
        try
        {
            await Api.ChangePasswordAsync(new ChangePasswordRequest(_currentPassword, _newPassword));
            _currentPassword = null;
            _newPassword = null;
            _repeatPassword = null;
            _passwordNotice = L["Settings.Password.Changed"];
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _passwordError = exception;
            _passwordFailure = L["Settings.Password.Failed"];
        }
        finally
        {
            _changingPassword = false;
        }
    }
}
