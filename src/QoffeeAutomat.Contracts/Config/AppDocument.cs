namespace QoffeeAutomat.Contracts.Config;

/// <summary>
/// A managed application document, <c>config/apps/&lt;id&gt;.json</c> (PLAN.md S06, D-052, T721): a program that can be started
/// and stopped from Home Assistant as a single <c>switch</c> entity with live running state. On the wire an app appears as the
/// generated command <c>app_&lt;id&gt;</c> and the binary metric <c>app.&lt;id&gt;.running</c> so QoffeeLink v1 requires no wire
/// changes. Members that the schema requires have no default; a missing member is reported by <c>DocumentValidator</c>.
/// </summary>
/// <param name="SchemaVersion">The schema version, 1.</param>
/// <param name="Id">The app id, <c>^[a-z][a-z0-9_]{0,58}$</c> so that <c>app_&lt;id&gt;</c> is a valid command id.</param>
/// <param name="Name">The display name.</param>
/// <param name="Enabled">A disabled app cannot be toggled and is not announced to Home Assistant.</param>
/// <param name="ExposeToHa">Whether the generated command and running metric are announced to Home Assistant.</param>
/// <param name="Executable">The executable path or binary name to launch.</param>
/// <param name="Args">Optional command-line arguments; each entry is passed as a separate argv item (D-012).</param>
/// <param name="WorkingDirectory">Optional working directory for the launched process.</param>
/// <param name="ProcessName">Optional process name override for running detection and stopping. When null or blank, it is derived from the filename of <paramref name="Executable"/> without <c>.exe</c>.</param>
/// <param name="RunAs">The execution context: <see cref="RunAsValues.User"/> (default) or <see cref="RunAsValues.UserElevated"/>.</param>
/// <param name="StopMode">How running instances are stopped, see <see cref="AppStopModes"/>.</param>
/// <param name="StopTimeoutSeconds">Seconds to wait for a graceful stop before giving up or killing (1..60, default 5).</param>
/// <param name="Description">Optional description of the application.</param>
/// <param name="Icon">Optional <c>mdi:</c> icon (defaults to <see cref="AppNames.DefaultIcon"/> on the wire).</param>
/// <param name="Revision">Incremented by the store on every save.</param>
/// <param name="UpdatedAt">The time of the last save.</param>
/// <param name="Origin">Where the document was authored, see <see cref="DocumentOrigins"/>.</param>
public sealed record AppDocument(
    int SchemaVersion,
    string Id,
    string Name,
    bool Enabled,
    bool ExposeToHa,
    string Executable,
    IReadOnlyList<string>? Args = null,
    string? WorkingDirectory = null,
    string? ProcessName = null,
    string RunAs = RunAsValues.User,
    string StopMode = AppStopModes.GracefulThenKill,
    int StopTimeoutSeconds = AppNames.DefaultStopTimeoutSeconds,
    string? Description = null,
    string? Icon = null,
    int? Revision = null,
    DateTimeOffset? UpdatedAt = null,
    string? Origin = null) : IConfigDocument
{
    /// <summary>Returns the effective process name used to detect and stop the application.</summary>
    public string GetEffectiveProcessName() => AppNames.EffectiveProcessName(Executable, ProcessName);
}

/// <summary>The values of <c>stopMode</c> of a managed application and <c>StopMode</c> of <c>process.stop</c>.</summary>
public static class AppStopModes
{
    /// <summary>Try a graceful stop first, wait up to the timeout, then force-kill any remaining instances.</summary>
    public const string GracefulThenKill = "graceful_then_kill";

    /// <summary>Only request a graceful stop and wait up to the timeout; do not force-kill.</summary>
    public const string Graceful = "graceful";

    /// <summary>Immediately force-kill matching processes.</summary>
    public const string Kill = "kill";

    /// <summary>All valid values, in the order the UI shows them.</summary>
    public static IReadOnlyList<string> All { get; } = [GracefulThenKill, Graceful, Kill];
}

/// <summary>The names and helpers that a managed application uses on the wire (PLAN.md S06, D-052, T721).</summary>
public static class AppNames
{
    /// <summary>The prefix of the generated command: <c>app_&lt;id&gt;</c>.</summary>
    public const string CommandPrefix = "app_";

    /// <summary>The prefix of the running state metric: <c>app.&lt;id&gt;.running</c>.</summary>
    public const string MetricPrefix = "app.";

    /// <summary>The suffix of the running state metric: <c>app.&lt;id&gt;.running</c>.</summary>
    public const string MetricSuffix = ".running";

    /// <summary>The name of the single boolean variable of the generated command.</summary>
    public const string Variable = "Running";

    /// <summary>The name of the virtual built-in action on the generated command; the command engine hands such a run to the app engine.</summary>
    public const string ActionName = "agent.app";

    /// <summary>The default Material Design icon for managed applications.</summary>
    public const string DefaultIcon = "mdi:application";

    /// <summary>The default timeout in seconds for graceful stops.</summary>
    public const int DefaultStopTimeoutSeconds = 5;

    /// <summary>The minimum allowed stop timeout in seconds.</summary>
    public const int MinStopTimeoutSeconds = 1;

    /// <summary>The maximum allowed stop timeout in seconds.</summary>
    public const int MaxStopTimeoutSeconds = 60;

    /// <summary>The maximum allowed length of an app id so <c>app_&lt;id&gt;</c> stays within 63 characters.</summary>
    public const int MaxAppIdLength = 59;

    /// <summary>Returns the id of the generated command for an app.</summary>
    /// <param name="appId">The app id.</param>
    /// <returns><c>app_&lt;appId&gt;</c>.</returns>
    public static string CommandId(string appId) => CommandPrefix + appId;

    /// <summary>Returns the id of the running state metric for an app.</summary>
    /// <param name="appId">The app id.</param>
    /// <returns><c>app.&lt;appId&gt;.running</c>.</returns>
    public static string MetricId(string appId) => MetricPrefix + appId + MetricSuffix;

    /// <summary>Extracts the app id from a generated command id (<c>app_&lt;id&gt;</c>).</summary>
    /// <param name="commandId">A command id.</param>
    /// <param name="appId">The app id when the method returns true.</param>
    /// <returns>True when <paramref name="commandId"/> has the prefix <c>app_</c> followed by at least one character.</returns>
    public static bool TryGetAppId(string? commandId, out string appId)
    {
        if (commandId is { Length: > 4 } && commandId.StartsWith(CommandPrefix, StringComparison.Ordinal))
        {
            appId = commandId[CommandPrefix.Length..];
            return true;
        }

        appId = string.Empty;
        return false;
    }

    /// <summary>Extracts the app id from a generated metric id (<c>app.&lt;id&gt;.running</c>).</summary>
    /// <param name="metricId">A metric id.</param>
    /// <param name="appId">The app id when the method returns true.</param>
    /// <returns>True when <paramref name="metricId"/> matches <c>app.&lt;id&gt;.running</c>.</returns>
    public static bool TryGetMetricAppId(string? metricId, out string appId)
    {
        if (metricId is not null
            && metricId.Length > MetricPrefix.Length + MetricSuffix.Length
            && metricId.StartsWith(MetricPrefix, StringComparison.Ordinal)
            && metricId.EndsWith(MetricSuffix, StringComparison.Ordinal))
        {
            appId = metricId[MetricPrefix.Length..^MetricSuffix.Length];
            return true;
        }

        appId = string.Empty;
        return false;
    }

    /// <summary>
    /// Derives the effective process name for an app: the explicit <paramref name="processName"/> when set,
    /// otherwise the file name of <paramref name="executable"/> (handling both <c>/</c> and <c>\</c> separators),
    /// with any trailing <c>.exe</c> removed (case-insensitively).
    /// </summary>
    /// <param name="executable">The executable path or binary name.</param>
    /// <param name="processName">The optional explicit process name.</param>
    /// <returns>The normalized process name, or an empty string if neither provides a name.</returns>
    public static string EffectiveProcessName(string? executable, string? processName)
    {
        string explicitName = NormalizeProcessName(processName);
        return explicitName.Length > 0 ? explicitName : NormalizeProcessName(executable);
    }

    /// <summary>
    /// Removes surrounding whitespace and matching or stray surrounding double and single quotes, as produced by the
    /// Windows Explorer command "Copy as path" (<c>"C:\Program Files\App\App.exe"</c>).
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <returns>The value without surrounding quotes and whitespace; empty for null.</returns>
    public static string TrimQuotes(string? value)
    {
        return string.IsNullOrEmpty(value) ? string.Empty : value.Trim().Trim('"', '\'').Trim();
    }

    /// <summary>Normalizes an executable path: trims whitespace and surrounding quotes. Inner spaces are kept.</summary>
    /// <param name="executable">The raw executable path.</param>
    /// <returns>The clean path to launch; empty for null or blank input.</returns>
    public static string NormalizeExecutablePath(string? executable) => TrimQuotes(executable);

    /// <summary>
    /// Normalizes a process name: trims whitespace and quotes, drops an accidental directory prefix (<c>/</c> or <c>\</c>)
    /// and a trailing <c>.exe</c> (case-insensitively).
    /// </summary>
    /// <param name="processName">The raw process name or path.</param>
    /// <returns>The bare process name; empty for null or blank input.</returns>
    public static string NormalizeProcessName(string? processName)
    {
        string trimmed = TrimQuotes(processName);
        int slash = trimmed.LastIndexOfAny(['/', '\\']);
        string fileName = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        return StripExeExtension(fileName);
    }

    /// <summary>Removes surrounding whitespace and quotes and a trailing <c>.exe</c> extension (case-insensitive) from a process name.</summary>
    /// <param name="name">The process name.</param>
    /// <returns>The name without quotes and a trailing <c>.exe</c>.</returns>
    public static string StripExeExtension(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        string trimmed = TrimQuotes(name);
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4
            ? trimmed[..^4]
            : trimmed;
    }
}
