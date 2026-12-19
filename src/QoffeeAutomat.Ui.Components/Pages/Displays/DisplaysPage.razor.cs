using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;

namespace QoffeeAutomat.Ui.Components.Pages.Displays;

/// <summary>Code-behind of <see cref="DisplaysPage"/> (PLAN.md S11, D-054, T727).</summary>
public partial class DisplaysPage
{
    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private IDialogService Dialogs { get; set; } = null!;

    private bool _loading = true;
    private bool _busy;
    private DisplayTopologySnapshot? _current;
    private IReadOnlyList<DisplayProfileDocument> _profiles = [];
    private string? _activeProfileId;
    private bool _pendingConfirmation;
    private int? _revertInSeconds;
    private ApiException? _loadError;
    private ApiException? _actionError;
    private string? _actionFailure;
    private string? _notice;
    private CancellationTokenSource? _countdownCts;

    private IReadOnlyList<DisplayMonitorConfig> CurrentMonitorConfigs =>
        _current is null ? [] : [.. _current.Monitors.Select(m => m.ToConfig())];

    /// <inheritdoc />
    protected override Task OnInitializedAsync() => ReloadAsync();

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        StopCountdown();
        return ValueTask.CompletedTask;
    }

    private string ActiveProfileLabel(string profileId)
    {
        DisplayProfileDocument? match = _profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
        return match is not null ? match.Name : profileId;
    }

    private async Task ReloadAsync()
    {
        _loading = true;
        _loadError = null;
        try
        {
            DisplayTopologySnapshot current = await Api.GetCurrentDisplaysAsync();
            DisplayProfileList list = await Api.GetDisplayProfilesAsync();
            _current = current;
            _profiles = list.Profiles;
            _activeProfileId = current.ActiveProfileId ?? list.ActiveProfileId;
            UpdatePending(current.PendingConfirmation || list.PendingConfirmation, current.RevertInSeconds ?? list.RevertInSeconds);
        }
        catch (ApiException exception)
        {
            _loadError = exception;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task CaptureNewAsync()
    {
        if (_current is null || _current.Monitors.Count == 0)
        {
            return;
        }

        ClearMessages();
        var parameters = new DialogParameters<DisplayProfileEditorDialog>
        {
            { d => d.InitialMonitors, CurrentMonitorConfigs },
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true };
        IDialogReference dialog = await Dialogs.ShowAsync<DisplayProfileEditorDialog>(L["Displays.CaptureNew"], parameters, options);
        DialogResult? result = await dialog.Result;
        if (result is { Canceled: false, Data: DisplayProfileDocument saved })
        {
            _notice = L.Format("Displays.Saved", saved.Name);
            await ReloadAsync();
        }
    }

    private async Task EditProfileAsync(DisplayProfileDocument profile)
    {
        ClearMessages();
        var parameters = new DialogParameters<DisplayProfileEditorDialog>
        {
            { d => d.Existing, profile },
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true };
        IDialogReference dialog = await Dialogs.ShowAsync<DisplayProfileEditorDialog>(L.Format("Displays.EditTitle", profile.Name), parameters, options);
        DialogResult? result = await dialog.Result;
        if (result is { Canceled: false, Data: DisplayProfileDocument saved })
        {
            _notice = L.Format("Displays.Saved", saved.Name);
            await ReloadAsync();
        }
    }

    private async Task OverwriteFromCurrentAsync(DisplayProfileDocument profile)
    {
        if (_current is null || _current.Monitors.Count == 0)
        {
            return;
        }

        ClearMessages();
        _busy = true;
        try
        {
            DisplayProfileDocument updated = profile with { Monitors = CurrentMonitorConfigs };
            await Api.PutDisplayProfileAsync(updated);
            _notice = L.Format("Displays.Overwritten", profile.Name);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("Displays.SaveFailed", profile.Name);
            _actionError = exception;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ApplyProfileAsync(DisplayProfileDocument profile)
    {
        ClearMessages();
        _busy = true;
        try
        {
            DisplayApplyResult result = await Api.ApplyDisplayProfileAsync(profile.Id, DisplayNames.DefaultConfirmSeconds);
            _notice = result.Message;
            UpdatePending(result.PendingConfirmation, result.RevertInSeconds);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("Displays.ApplyFailed", profile.Name);
            _actionError = exception;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ConfirmPendingAsync()
    {
        ClearMessages();
        _busy = true;
        try
        {
            DisplayApplyResult result = await Api.ConfirmDisplayChangeAsync();
            _notice = result.Message;
            UpdatePending(false, null);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L["Displays.ConfirmFailed"];
            _actionError = exception;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task RevertPendingAsync()
    {
        ClearMessages();
        _busy = true;
        try
        {
            DisplayApplyResult result = await Api.RevertDisplayChangeAsync();
            _notice = result.Message;
            UpdatePending(false, null);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L["Displays.RevertFailed"];
            _actionError = exception;
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteProfileAsync(DisplayProfileDocument profile)
    {
        bool? confirmed = await Dialogs.ShowMessageBoxAsync(
            L["Displays.Delete"],
            L.Format("Displays.Delete.Confirm", profile.Name),
            yesText: L["Displays.Delete"],
            cancelText: L["Common.Cancel"]);
        if (confirmed != true)
        {
            return;
        }

        ClearMessages();
        _busy = true;
        try
        {
            await Api.DeleteDisplayProfileAsync(profile.Id);
            _notice = L.Format("Displays.Deleted", profile.Name);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("Displays.DeleteFailed", profile.Name);
            _actionError = exception;
        }
        finally
        {
            _busy = false;
        }
    }

    private void ClearMessages()
    {
        _actionError = null;
        _actionFailure = null;
        _notice = null;
    }

    private void UpdatePending(bool pending, int? seconds)
    {
        _pendingConfirmation = pending;
        _revertInSeconds = seconds;
        StopCountdown();
        if (pending && seconds is > 0)
        {
            _countdownCts = new CancellationTokenSource();
            _ = RunCountdownAsync(_countdownCts.Token);
        }
    }

    private async Task RunCountdownAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken) && _pendingConfirmation && _revertInSeconds is > 0)
            {
                _revertInSeconds--;
                await InvokeAsync(StateHasChanged);
                if (_revertInSeconds <= 0)
                {
                    await InvokeAsync(ReloadAsync);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled when confirmed, reverted, or disposed.
        }
    }

    private void StopCountdown()
    {
        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
        _countdownCts = null;
    }
}
