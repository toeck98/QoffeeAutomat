using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Pages.Apps;

/// <summary>
/// Lists and controls managed applications (<c>config/apps/&lt;id&gt;.json</c>, PLAN.md S06, D-052, T721).
/// Each enabled and exposed app becomes a Home Assistant switch entity (<c>app_&lt;id&gt;</c>) backed by the live
/// running metric (<c>app.&lt;id&gt;.running</c>).
/// </summary>
public partial class AppsPage
{
    private readonly List<AppItem> _apps = [];
    private readonly HashSet<string> _busy = new(StringComparer.Ordinal);
    private ApiException? _listError;
    private ApiException? _actionError;
    private string _actionFailure = string.Empty;
    private string? _notice;
    private bool _loading = true;

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private SessionState Session { get; set; } = null!;

    [Inject]
    private IDialogService Dialogs { get; set; } = null!;

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
        _loading = false;
    }

    private static string Aria(string action, AppDocument app) => action + ": " + app.Name;

    private bool IsBusy(AppDocument app) => _busy.Contains(app.Id);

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

    private async Task LoadAsync()
    {
        _listError = null;
        try
        {
            AppList list = await Api.GetAppsAsync();
            _apps.Clear();
            _apps.AddRange(list.Apps.OrderBy(item => item.App.Id, StringComparer.Ordinal));
        }
        catch (ApiException exception) when (exception.IsUnauthorized)
        {
            Session.MarkSignedOut();
        }
        catch (ApiException exception)
        {
            _listError = exception;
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
        if (result is { Canceled: false })
        {
            _notice = existing is null ? L["Apps.Notice.Created"] : L["Apps.Notice.Updated"];
            await LoadAsync();
        }
    }

    private async Task ToggleRunningAsync(AppDocument app, bool running)
    {
        _actionError = null;
        _notice = null;
        _busy.Add(app.Id);
        try
        {
            await Api.ControlAppAsync(app.Id, running);
            _notice = running
                ? L.Format("Apps.Notice.Started", app.Name)
                : L.Format("Apps.Notice.Stopped", app.Name);
            await LoadAsync();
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
        _actionError = null;
        _notice = null;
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
            _actionFailure = L.Format("Apps.Error.SaveFailed", original.Name);
            _actionError = exception;
        }
        finally
        {
            _busy.Remove(original.Id);
        }
    }

    private async Task DeleteAsync(AppDocument app)
    {
        bool? confirmed = await Dialogs.ShowMessageBoxAsync(
            L["Apps.Delete.Title"],
            L.Format("Apps.Delete.Confirm", app.Name),
            yesText: L["Apps.Delete"],
            cancelText: L["Common.Cancel"]);
        if (confirmed != true)
        {
            return;
        }

        _actionError = null;
        _notice = null;
        _busy.Add(app.Id);
        try
        {
            await Api.DeleteAppAsync(app.Id);
            _apps.RemoveAll(item => string.Equals(item.App.Id, app.Id, StringComparison.Ordinal));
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
}
