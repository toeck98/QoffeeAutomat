using QoffeeAutomat.Contracts.Config;

namespace QoffeeAutomat.Contracts.Api;

/// <summary>The live running state of a managed application (<c>GET /api/v1/apps</c>, PLAN.md S06, S08, D-052, T721).</summary>
/// <param name="AppId">The app id.</param>
/// <param name="Running">True when a matching process is currently running.</param>
/// <param name="EffectiveProcessName">The normalized process name checked for running state and stopping.</param>
public sealed record AppState(
    string AppId,
    bool Running,
    string EffectiveProcessName);

/// <summary>A managed application document paired with its live state, as returned by <c>GET /api/v1/apps</c> and <c>GET /api/v1/apps/{id}</c>.</summary>
/// <param name="App">The application document.</param>
/// <param name="State">The live running state.</param>
public sealed record AppItem(AppDocument App, AppState State);

/// <summary>Response of <c>GET /api/v1/apps</c>.</summary>
/// <param name="Apps">All managed applications, ordered by id.</param>
public sealed record AppList(IReadOnlyList<AppItem> Apps);

/// <summary>Body of <c>POST /api/v1/apps/{id}/control</c> to start or stop an application.</summary>
/// <param name="Running">True to start the application, false to stop it.</param>
public sealed record AppControlRequest(bool Running);

/// <summary>Response of <c>GET /api/v1/apps/processes</c>: the running-process picker of the app editor (T723).</summary>
/// <param name="Processes">The distinct names of the running processes without directory and <c>.exe</c>, sorted ignoring case.</param>
public sealed record RunningProcessList(IReadOnlyList<string> Processes);

/// <summary>Response of an accepted start/stop request (HTTP 202); follow it with <c>/runs/{runId}</c> or by refreshing the app list.</summary>
/// <param name="RunId">The run of the generated command <c>app_&lt;id&gt;</c>.</param>
/// <param name="AppId">The app id.</param>
/// <param name="Running">The requested state.</param>
public sealed record AppControlStarted(string RunId, string AppId, bool Running);
