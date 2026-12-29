using System.Text.Json;
using System.Text.Json.Serialization;
using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Contracts.Api;

/// <summary>Which settings can be changed without restarting G-Helper (PLAN.md S11, D-058, T728).</summary>
/// <param name="PerformanceMode">Whether the firmware accepts the performance mode.</param>
/// <param name="ChargeLimit">Whether the firmware accepts the battery charge limit.</param>
/// <param name="Message">Why something is not available; null when everything is.</param>
public sealed record GHelperLiveCapability(bool PerformanceMode, bool ChargeLimit, string? Message = null)
{
    /// <summary>Whether anything can be changed live.</summary>
    [JsonIgnore]
    public bool Any => PerformanceMode || ChargeLimit;
}

/// <summary>How G-Helper was found, the values of <see cref="GHelperStatus.Source"/>.</summary>
public static class GHelperSources
{
    /// <summary>The path in the agent settings.</summary>
    public const string Settings = "settings";

    /// <summary>The running process.</summary>
    public const string Process = "process";

    /// <summary>The startup task in the Task Scheduler.</summary>
    public const string Task = "task";
}

/// <summary>Response of <c>GET /api/v1/ghelper/status</c> (PLAN.md S08, D-058, T728).</summary>
/// <param name="Supported">False when this platform cannot work with G-Helper at all.</param>
/// <param name="Available">False while nobody can be asked, for example because no user is logged in. The other members are then the last known ones.</param>
/// <param name="Installed">Whether G-Helper was found.</param>
/// <param name="ManualPath">Whether a path is set in the agent settings.</param>
/// <param name="Running">Whether G-Helper runs in the session of the user.</param>
/// <param name="ConfigReadable">Whether the configuration file of G-Helper could be read.</param>
/// <param name="Live">What can be changed without a restart.</param>
/// <param name="Source">How G-Helper was found, one of <see cref="GHelperSources"/>; null when it was not.</param>
/// <param name="ExePath">The path of <c>GHelper.exe</c>.</param>
/// <param name="ConfigPath">The path of the configuration file.</param>
/// <param name="ActiveProfileId">The id of the profile that matches the settings of G-Helper; null for none.</param>
/// <param name="Message">What is wrong, for example why the configuration cannot be read.</param>
public sealed record GHelperStatus(
    bool Supported,
    bool Available,
    bool Installed,
    bool ManualPath,
    bool Running,
    bool ConfigReadable,
    GHelperLiveCapability Live,
    string? Source = null,
    string? ExePath = null,
    string? ConfigPath = null,
    string? ActiveProfileId = null,
    string? Message = null)
{
    /// <summary>Whether the UI shows the page in its menu: G-Helper was found, or the user named a path.</summary>
    [JsonIgnore]
    public bool ShowInMenu => Supported && (Installed || ManualPath);
}

/// <summary>Response of <c>GET /api/v1/ghelper/config</c>: the live settings of G-Helper, ready to be taken over into a profile.</summary>
/// <param name="Settings">The settings that the editor has form fields for.</param>
/// <param name="ExtraConfig">The other settings of the current performance mode, for example its fan curves.</param>
/// <param name="Config">Everything in the configuration file.</param>
public sealed record GHelperConfigSnapshot(
    GHelperProfileSettings Settings,
    IReadOnlyDictionary<string, JsonElement> ExtraConfig,
    IReadOnlyDictionary<string, JsonElement> Config);

/// <summary>Response of <c>GET /api/v1/ghelper/profiles</c>.</summary>
/// <param name="Profiles">All G-Helper profiles, ordered by id.</param>
/// <param name="ActiveProfileId">The id of the profile that matches the settings of G-Helper; null for none.</param>
public sealed record GHelperProfileList(IReadOnlyList<GHelperProfileDocument> Profiles, string? ActiveProfileId);

/// <summary>Response of <c>POST /api/v1/ghelper/profiles/{id}/apply</c>.</summary>
/// <param name="Applied">Whether the profile was applied.</param>
/// <param name="Message">What happened, or why not.</param>
/// <param name="Mode">How it was applied, one of <see cref="GHelperApplyModes"/>; null when it was not.</param>
/// <param name="FellBack">True when the live way was wanted but G-Helper had to be restarted.</param>
/// <param name="ErrorCode">A QoffeeLink error code such as <c>no_session</c> when the profile was not applied.</param>
public sealed record GHelperApplyResult(bool Applied, string Message, string? Mode = null, bool FellBack = false, string? ErrorCode = null);
