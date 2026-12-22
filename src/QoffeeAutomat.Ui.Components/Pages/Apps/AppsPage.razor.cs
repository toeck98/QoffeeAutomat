using System.Globalization;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Pages.Dashboard;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Pages.Apps;

/// <summary>
/// Lists and controls managed applications (<c>config/apps/&lt;id&gt;.json</c>, PLAN.md S06, D-052, T721).
/// Each enabled and exposed app becomes a Home Assistant switch entity (<c>app_&lt;id&gt;</c>) backed by the live
/// running metric (<c>app.&lt;id&gt;.running</c>). The agent accepts a start or a stop at once and carries it out in the
/// background, so after it was accepted the page shows the app as starting or stopping and reads the state until the app has
/// reached it (or the time is up). While the page is visible it also reads the state now and then, to follow changes made
/// elsewhere (Home Assistant, the PC itself); a hidden tab reads nothing.
/// </summary>
public partial class AppsPage
{
    private readonly List<AppItem> _apps = [];
    private readonly HashSet<string> _busy = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingControl> _pending = new(StringComparer.Ordinal);

    // A MudSwitch keeps the state that the user gave it when the value that it is passed does not change. A new key makes the
    // switch start again from the state that the page knows, which is how a refused or a timed out change springs back.
    private readonly Dictionary<string, int> _versions = new(StringComparer.Ordinal);
    private ApiException? _listError;
    private ApiException? _actionError;
    private string _actionFailure = string.Empty;
    private string? _notice;
    private string? _warning;
    private bool _loading = true;
    private bool _unauthorized;
    private bool _visible = true;
    private bool _visibilityKnown;
    private LiveFeed? _live;
    private IAsyncDisposable? _visibilitySubscription;

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private SessionState Session { get; set; } = null!;

    [Inject]
    private IDialogService Dialogs { get; set; } = null!;

    [Inject]
    private IBrowserInterop Browser { get; set; } = null!;

    [Inject]
    private AppsOptions Options { get; set; } = null!;

    [Inject]
    private TimeProvider Time { get; set; } = null!;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
        _loading = false;
        if (IsDisposed || _unauthorized)
        {
            return;
        }

        // Listen first, then ask, so that a change in between is not lost.
        IAsyncDisposable subscription = await Browser.SubscribePageVisibilityAsync(OnVisibilityChangedAsync);
        if (IsDisposed)
        {
            await subscription.DisposeAsync();
            return;
        }

        _visibilitySubscription = subscription;
        bool visible = await Browser.IsPageVisibleAsync();
        if (IsDisposed)
        {
            return;
        }

        if (!_visibilityKnown)
        {
            _visible = visible;
        }

        StartLive();
    }

    /// <inheritdoc />
    protected override async ValueTask OnDisposeAsync()
    {
        await StopLiveAsync();
        IAsyncDisposable? subscription = _visibilitySubscription;
        _visibilitySubscription = null;
        if (subscription is not null)
        {
            await subscription.DisposeAsync();
        }
    }

    private static string Aria(string action, AppDocument app) => action + ": " + app.Name;

    private bool IsPending(AppDocument app) => _pending.ContainsKey(app.Id);

    /// <summary>An app is busy while a request for it is on its way or while the page waits for a start or a stop to show.</summary>
    private bool IsBusy(AppDocument app) => _busy.Contains(app.Id) || _pending.ContainsKey(app.Id);

    /// <summary>What the run switch shows: the state that was asked for while it is not reached yet, the real state otherwise.</summary>
    private bool PendingOrRunning(AppDocument app, AppState state)
    {
        return _pending.TryGetValue(app.Id, out PendingControl? pending) ? pending.TargetRunning : state.Running;
    }

    private string RunLabel(AppDocument app, AppState state)
    {
        if (_pending.TryGetValue(app.Id, out PendingControl? pending))
        {
            return pending.TargetRunning ? L["Apps.Switch.Starting"] : L["Apps.Switch.Stopping"];
        }

        return state.Running ? L["Apps.Switch.Stop"] : L["Apps.Switch.Start"];
    }

    private string RunState(AppDocument app, AppState state)
    {
        if (_pending.TryGetValue(app.Id, out PendingControl? pending))
        {
            return pending.TargetRunning ? "starting" : "stopping";
        }

        return state.Running ? "running" : "stopped";
    }

    private string RunKey(AppDocument app) => SwitchKey("run", app.Id);

    private string EnabledKey(AppDocument app) => SwitchKey("enabled", app.Id);

    private string ExposeKey(AppDocument app) => SwitchKey("expose", app.Id);

    private string SwitchKey(string kind, string id)
    {
        return kind + "-" + id + "-" + _versions.GetValueOrDefault(id).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Makes the switches of an app start again from the state that the page knows.</summary>
    private void NewSwitches(string id)
    {
        _versions[id] = _versions.GetValueOrDefault(id) + 1;
    }

    private string RunAsLabel(string runAs) => runAs switch
    {
        RunAsValues.UserElevated => L["Apps.RunAs.UserElevated"],
        _ => L["Apps.RunAs.User"],
    };

    private string StopModeLabel(string stopMode) => stopMode switch
    {
        AppStopModes.Graceful => L["Apps.StopMode.Graceful"],
        AppStopModes.Kill => L["Apps.StopMode.Kill"],
        _ => L["Apps.StopMode.GracefulThenKill"],
    };

    private async Task ReloadAsync()
    {
        _loading = true;
        await LoadAsync();
        _loading = false;
    }

    /// <summary>Reads the apps for the user: a failure is shown. The loading bar is the caller's business, so that the list does not flicker.</summary>
    private async Task LoadAsync()
    {
        _listError = null;
        try
        {
            ApplyList(await Api.GetAppsAsync());
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            _unauthorized = true;
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _listError = exception;
        }
    }

    /// <summary>
    /// Reads the apps for the live loop. A failure is not shown: the page keeps what it knows and the next round asks again.
    /// Returns false when the loop must end (the page was left or the session is over).
    /// </summary>
    private async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            AppList list = await Api.GetAppsAsync(cancellationToken);
            if (IsDisposed)
            {
                return false;
            }

            _listError = null;
            ApplyList(list);
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            _unauthorized = true;
            Session.MarkSignedOut();
            return false;
        }
        catch (ApiException)
        {
            // The agent could not be reached for a moment. A start or a stop that waited for too long still ends.
            ExpirePending(Time.GetUtcNow());
        }

        if (IsDisposed)
        {
            return false;
        }

        StateHasChanged();
        return true;
    }

    /// <summary>
    /// Takes over the apps that the agent reported. An app that waits for a start or a stop keeps showing the state that was asked
    /// for until it has been reached or the time is up; every other change of an app (made elsewhere) is shown at once.
    /// </summary>
    private void ApplyList(AppList list)
    {
        DateTimeOffset now = Time.GetUtcNow();
        List<AppItem> fresh = [.. list.Apps.OrderBy(item => item.App.Id, StringComparer.Ordinal)];
        Dictionary<string, AppItem> known = _apps.ToDictionary(item => item.App.Id, StringComparer.Ordinal);

        foreach (AppItem item in fresh)
        {
            string id = item.App.Id;
            if (_pending.TryGetValue(id, out PendingControl? pending))
            {
                if (item.State.Running == pending.TargetRunning)
                {
                    _pending.Remove(id);
                    NewSwitches(id);
                    _notice = pending.TargetRunning
                        ? L.Format("Apps.Notice.Started", item.App.Name)
                        : L.Format("Apps.Notice.Stopped", item.App.Name);
                }
                else if (now >= pending.Deadline)
                {
                    TimeOut(id, pending, item.App.Name);
                }
            }
            else if (known.TryGetValue(id, out AppItem? before) && SwitchesDiffer(before, item))
            {
                NewSwitches(id);
            }
        }

        // An app that was deleted meanwhile (in another browser, say) cannot be waited for any more.
        foreach (string id in _pending.Keys.ToArray())
        {
            if (!fresh.Exists(item => string.Equals(item.App.Id, id, StringComparison.Ordinal)))
            {
                _pending.Remove(id);
                _versions.Remove(id);
            }
        }

        _apps.Clear();
        _apps.AddRange(fresh);
    }

    private static bool SwitchesDiffer(AppItem before, AppItem after)
    {
        return before.State.Running != after.State.Running
            || before.App.Enabled != after.App.Enabled
            || before.App.ExposeToHa != after.App.ExposeToHa;
    }

    /// <summary>Gives up waiting for apps whose time is up; used when the agent cannot be asked.</summary>
    private void ExpirePending(DateTimeOffset now)
    {
        foreach (KeyValuePair<string, PendingControl> entry in _pending.ToArray())
        {
            if (now >= entry.Value.Deadline)
            {
                AppItem? item = _apps.Find(candidate => string.Equals(candidate.App.Id, entry.Key, StringComparison.Ordinal));
                TimeOut(entry.Key, entry.Value, item?.App.Name ?? entry.Key);
            }
        }
    }

    private void TimeOut(string id, PendingControl pending, string name)
    {
        _pending.Remove(id);
        NewSwitches(id);

        // The request was shown as a notice while it was pending; it did not come true, so the notice goes.
        _notice = null;
        _warning = pending.TargetRunning
            ? L.Format("Apps.Warning.StartTimeout", name)
            : L.Format("Apps.Warning.StopTimeout", name);
    }

    private TimeSpan ControlTimeoutOf(AppDocument app)
    {
        return TimeSpan.FromSeconds(Math.Max(app.StopTimeoutSeconds + 5, (int)Options.ControlTimeout.TotalSeconds));
    }

    private async Task OnVisibilityChangedAsync(bool visible)
    {
        await InvokeAsync(async () =>
        {
            _visibilityKnown = true;
            _visible = visible;
            if (IsDisposed)
            {
                return;
            }

            await StopLiveAsync();
            if (visible && !_unauthorized)
            {
                // The state may be old after a while in the background: read it again, then go on.
                if (await RefreshAsync(CancellationToken.None))
                {
                    StartLive();
                }
            }

            if (!IsDisposed)
            {
                StateHasChanged();
            }
        });
    }

    /// <summary>Starts the loop that reads the apps, unless it runs already, the tab is hidden or the page is gone.</summary>
    private void StartLive()
    {
        if (IsDisposed || _unauthorized || !_visible || _live is not null)
        {
            return;
        }

        _live = new LiveFeed(RunLiveAsync);
    }

    private async Task StopLiveAsync()
    {
        LiveFeed? live = _live;
        _live = null;
        if (live is not null)
        {
            await live.DisposeAsync();
        }
    }

    /// <summary>Reads the apps now and starts the loop again, so that its pace follows what is pending.</summary>
    private async Task RestartLiveAsync()
    {
        await StopLiveAsync();
        if (IsDisposed || _unauthorized || !_visible)
        {
            return;
        }

        // The agent has accepted the request, and it may have been carried out already.
        if (await RefreshAsync(CancellationToken.None))
        {
            StartLive();
        }
    }

    /// <summary>One loop for both jobs: it asks quickly while a start or a stop is pending and slowly otherwise.</summary>
    private async Task RunLiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TimeSpan delay = _pending.Count > 0 ? Options.PollInterval : Options.RefreshInterval;
                await Task.Delay(delay, Time, cancellationToken);

                // InvokeAsync hands back no result, so the answer of the round is taken from a local.
                bool again = false;
                await InvokeAsync(async () => again = await RefreshAsync(cancellationToken));
                if (!again)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The page was left or hidden.
        }
        catch (ObjectDisposedException)
        {
            // The page was left while a round was running.
        }
    }

    private async Task CreateAsync()
    {
        await OpenEditorAsync(existing: null);
    }

    private async Task EditAsync(AppDocument app)
    {
        await OpenEditorAsync(existing: app);
    }

    private async Task OpenEditorAsync(AppDocument? existing)
    {
        _actionError = null;
        _notice = null;
        _warning = null;

        var parameters = new DialogParameters<AppEditorDialog>
        {
            { dialog => dialog.Existing, existing },
        };
        var options = new DialogOptions
        {
            CloseButton = true,
            FullWidth = true,
            MaxWidth = MaxWidth.Small,
            BackdropClick = false,
        };
        string title = existing is null ? L["Apps.Dialog.NewTitle"] : L.Format("Apps.Dialog.EditTitle", existing.Name);
        IDialogReference reference = await Dialogs.ShowAsync<AppEditorDialog>(title, parameters, options);
        DialogResult? result = await reference.Result;
        if (result is { Canceled: false } && !IsDisposed)
        {
            _notice = existing is null ? L["Apps.Notice.Created"] : L["Apps.Notice.Updated"];
            await LoadAsync();
        }
    }

    private async Task ToggleRunningAsync(AppDocument app, bool running)
    {
        if (IsDisposed)
        {
            return;
        }

        if (IsBusy(app))
        {
            // A second click while the first is on its way: the switch goes back to what the page shows.
            NewSwitches(app.Id);
            return;
        }

        _actionError = null;
        _notice = null;
        _warning = null;
        _busy.Add(app.Id);
        bool accepted = false;
        try
        {
            AppControlStarted started = await Api.ControlAppAsync(app.Id, running);
            if (IsDisposed)
            {
                return;
            }

            // Accepted, not done: the agent starts or stops the process in the background. The app counts as started or stopped
            // when the running state says so, which the live loop reads until then.
            _pending[app.Id] = new PendingControl(running, Time.GetUtcNow() + ControlTimeoutOf(app), started.RunId);
            _notice = running
                ? L.Format("Apps.Notice.Starting", app.Name)
                : L.Format("Apps.Notice.Stopping", app.Name);
            accepted = true;
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _actionFailure = running
                ? L.Format("Apps.Error.StartFailed", app.Name)
                : L.Format("Apps.Error.StopFailed", app.Name);
            _actionError = exception;
        }
        finally
        {
            _busy.Remove(app.Id);
            NewSwitches(app.Id);
        }

        if (accepted)
        {
            await RestartLiveAsync();
        }
    }

    private async Task SetEnabledAsync(AppDocument app, bool enabled)
    {
        await SavePatchAsync(app, app with { Enabled = enabled });
    }

    private async Task SetExposeToHaAsync(AppDocument app, bool exposeToHa)
    {
        await SavePatchAsync(app, app with { ExposeToHa = exposeToHa });
    }

    private async Task SavePatchAsync(AppDocument original, AppDocument updated)
    {
        if (IsDisposed)
        {
            return;
        }

        if (IsBusy(original))
        {
            NewSwitches(original.Id);
            return;
        }

        _actionError = null;
        _notice = null;
        _warning = null;
        _busy.Add(original.Id);
        try
        {
            AppDocument saved = await Api.PutAppAsync(updated);
            int index = _apps.FindIndex(item => string.Equals(item.App.Id, saved.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                _apps[index] = _apps[index] with { App = saved };
            }
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            // Nothing was saved: the switch goes back to the saved state below, and the error says why.
            _actionFailure = L.Format("Apps.Error.SaveFailed", original.Name);
            _actionError = exception;
        }
        finally
        {
            _busy.Remove(original.Id);
            NewSwitches(original.Id);
        }
    }

    private async Task DeleteAsync(AppDocument app)
    {
        bool? confirmed = await Dialogs.ShowMessageBoxAsync(
            L["Apps.Delete.Title"],
            L.Format("Apps.Delete.Confirm", app.Name),
            yesText: L["Apps.Delete"],
            cancelText: L["Common.Cancel"]);
        if (confirmed != true || IsDisposed)
        {
            return;
        }

        _actionError = null;
        _notice = null;
        _warning = null;
        _busy.Add(app.Id);
        try
        {
            await Api.DeleteAppAsync(app.Id);
            _apps.RemoveAll(item => string.Equals(item.App.Id, app.Id, StringComparison.Ordinal));
            _pending.Remove(app.Id);
            _versions.Remove(app.Id);
            _notice = L.Format("Apps.Notice.Deleted", app.Name);
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("Apps.Error.DeleteFailed", app.Name);
            _actionError = exception;
        }
        finally
        {
            _busy.Remove(app.Id);
        }
    }

    /// <summary>A start or a stop that the agent accepted and that has not shown in the running state yet.</summary>
    /// <param name="TargetRunning">True for a start, false for a stop.</param>
    /// <param name="Deadline">The time after which the page gives up waiting.</param>
    /// <param name="RunId">The id of the run that the agent started for the request.</param>
    private sealed record PendingControl(bool TargetRunning, DateTimeOffset Deadline, string RunId);
}
