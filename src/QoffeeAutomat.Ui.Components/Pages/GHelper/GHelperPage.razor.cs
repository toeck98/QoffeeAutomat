using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;

namespace QoffeeAutomat.Ui.Components.Pages.GHelper;

/// <summary>Code-behind of <see cref="GHelperPage"/> (PLAN.md S11, D-057, T728).</summary>
public partial class GHelperPage
{
    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private IDialogService Dialogs { get; set; } = null!;

    private bool _loading = true;
    private bool _busy;
    private bool _applying;
    private GHelperStatus? _status;
    private string? _liveConfig;
    private IReadOnlyList<GHelperProfileDocument> _profiles = [];
    private ApiException? _loadError;
    private ApiException? _actionError;
    private string? _actionFailure;
    private string? _notice;

    /// <inheritdoc />
    protected override Task OnInitializedAsync() => ReloadAsync();

    private static string LiveKey(GHelperLiveCapability live)
    {
        return (live.PerformanceMode, live.ChargeLimit) switch
        {
            (true, true) => "GHelper.Live.Both",
            (true, false) => "GHelper.Live.PerformanceMode",
            (false, true) => "GHelper.Live.ChargeLimit",
            _ => "GHelper.Live.None",
        };
    }

    private string ActiveProfileLabel()
    {
        if (_status?.ActiveProfileId is not { } id)
        {
            return L["GHelper.Profile.Custom"];
        }

        return _profiles.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.Ordinal))?.Name ?? id;
    }

    /// <summary>A restart needs G-Helper and a logged-in user; a live change only needs the firmware, whose answer comes from the agent.</summary>
    private bool CanApply(GHelperProfileDocument profile)
    {
        return _status is { Supported: true }
            && (_status is { Available: true, Installed: true } || string.Equals(profile.ApplyMode, GHelperApplyModes.Live, StringComparison.Ordinal));
    }

    private async Task ReloadAsync()
    {
        _loading = true;
        _loadError = null;
        try
        {
            GHelperStatus status = await Api.GetGHelperStatusAsync();
            GHelperProfileList list = await Api.GetGHelperProfilesAsync();
            _status = status;
            _profiles = list.Profiles;
            _liveConfig = status.ConfigReadable ? await ReadLiveConfigAsync() : null;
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

    private async Task<string?> ReadLiveConfigAsync()
    {
        try
        {
            GHelperConfigSnapshot snapshot = await Api.GetGHelperConfigAsync();
            return GHelperText.FormatJson(snapshot.Config);
        }
        catch (ApiException)
        {
            // Only an extra view; the status above says whether the configuration can be read.
            return null;
        }
    }

    private async Task OpenEditorAsync(GHelperProfileDocument? profile)
    {
        ClearMessages();
        var parameters = new DialogParameters<GHelperProfileEditorDialog>
        {
            { dialog => dialog.Existing, profile },
            { dialog => dialog.CanCapture, _status is { ConfigReadable: true } },
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true };
        string title = profile is null ? L["GHelper.New"] : L.Format("GHelper.EditTitle", profile.Name);
        IDialogReference reference = await Dialogs.ShowAsync<GHelperProfileEditorDialog>(title, parameters, options);
        DialogResult? result = await reference.Result;
        if (result is { Canceled: false, Data: GHelperProfileDocument saved })
        {
            _notice = L.Format("GHelper.Saved", saved.Name);
            await ReloadAsync();
        }
    }

    private async Task ApplyAsync(GHelperProfileDocument profile)
    {
        ClearMessages();
        _busy = true;
        _applying = true;
        try
        {
            GHelperApplyResult result = await Api.ApplyGHelperProfileAsync(profile.Id);
            _applying = false;
            _notice = result.Message;
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("GHelper.ApplyFailed", profile.Name);
            _actionError = exception;
        }
        finally
        {
            _busy = false;
            _applying = false;
        }
    }

    private async Task DeleteAsync(GHelperProfileDocument profile)
    {
        bool? confirmed = await Dialogs.ShowMessageBoxAsync(
            L["GHelper.Delete"],
            L.Format("GHelper.Delete.Confirm", profile.Name),
            yesText: L["GHelper.Delete"],
            cancelText: L["Common.Cancel"]);
        if (confirmed != true)
        {
            return;
        }

        ClearMessages();
        _busy = true;
        try
        {
            await Api.DeleteGHelperProfileAsync(profile.Id);
            _notice = L.Format("GHelper.Deleted", profile.Name);
            await ReloadAsync();
        }
        catch (ApiException exception)
        {
            _actionFailure = L.Format("GHelper.DeleteFailed", profile.Name);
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
}
