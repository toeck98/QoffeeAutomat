using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Ui.Components.Api;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Layout;

/// <summary>
/// Code-behind of <see cref="NavMenu"/>. The entry of G-Helper (D-058, T728) is only there when the agent found G-Helper on the PC or its path is
/// set; the agent is asked after the sign-in and again, at most every few seconds, when the user goes to another page.
/// </summary>
public partial class NavMenu
{
    private static readonly TimeSpan RefreshPause = TimeSpan.FromSeconds(5);

    private bool _showGHelper;
    private bool _asking;
    private long? _asked;

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [Inject]
    private NavigationManager Navigation { get; set; } = null!;

    [Inject]
    private SessionState Session { get; set; } = null!;

    /// <inheritdoc />
    protected override Task OnInitializedAsync()
    {
        Session.Changed += OnSessionChanged;
        Navigation.LocationChanged += OnLocationChanged;
        return RefreshAsync(force: true);
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        Session.Changed -= OnSessionChanged;
        Navigation.LocationChanged -= OnLocationChanged;
        return ValueTask.CompletedTask;
    }

    private void OnSessionChanged(object? sender, EventArgs e) => _ = InvokeAsync(() => RefreshAsync(force: true));

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _ = InvokeAsync(() => RefreshAsync(force: false));

    private async Task RefreshAsync(bool force)
    {
        if (IsDisposed || _asking || (!force && _asked is { } last && Stopwatch.GetElapsedTime(last) < RefreshPause))
        {
            return;
        }

        bool show = false;
        if (Session.Status == SignInStatus.SignedIn)
        {
            _asking = true;
            _asked = Stopwatch.GetTimestamp();
            try
            {
                GHelperStatus status = await Api.GetGHelperStatusAsync();
                show = status.ShowInMenu;
            }
            catch (ApiException)
            {
                // The menu is no place for an error; the entry stays as it is until the next answer.
                show = _showGHelper;
            }
            finally
            {
                _asking = false;
            }
        }

        if (show != _showGHelper && !IsDisposed)
        {
            _showGHelper = show;
            StateHasChanged();
        }
    }
}
