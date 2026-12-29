using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;

namespace QoffeeAutomat.Ui.Components.Pages.GHelper;

/// <summary>
/// Code-behind of <see cref="GHelperProfileEditorDialog"/> (PLAN.md S11, D-058, T728). An empty field leaves the setting of G-Helper alone. A
/// profile that is applied live only has the performance mode and the charge limit, so the other fields are hidden and not saved then.
/// </summary>
public partial class GHelperProfileEditorDialog
{
    private static readonly int? MinWatts = GHelperNames.MinWatts;
    private static readonly int? MaxWatts = GHelperNames.MaxWatts;

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    /// <summary>The profile to edit, or null for a new one.</summary>
    [Parameter]
    public GHelperProfileDocument? Existing { get; set; }

    /// <summary>Whether the configuration of G-Helper can be read now.</summary>
    [Parameter]
    public bool CanCapture { get; set; }

    private bool _isEdit;
    private string _id = string.Empty;
    private string _name = string.Empty;
    private string _icon = GHelperNames.DefaultIcon;
    private string _description = string.Empty;
    private bool _enabled = true;
    private bool _exposeToHa = true;
    private string _applyMode = GHelperApplyModes.Restart;
    private bool _fallback = true;
    private int? _revision;

    private string _performanceMode = string.Empty;
    private string _gpuMode = string.Empty;
    private int? _chargeLimit;
    private int? _refreshRate;
    private int? _sustained;
    private int? _slow;
    private int? _fast;
    private int? _cpu;
    private string _keyboardBrightness = string.Empty;
    private string _keyboardMode = string.Empty;
    private string _keyboardColor = string.Empty;
    private string _keyboardSpeed = string.Empty;
    private string _extra = string.Empty;

    private bool _saving;
    private bool _capturing;
    private bool _captured;
    private string? _validationMessage;
    private ApiException? _saveError;

    private bool IsLive => string.Equals(_applyMode, GHelperApplyModes.Live, StringComparison.Ordinal);

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        if (Existing is null)
        {
            return;
        }

        _isEdit = true;
        _id = Existing.Id;
        _name = Existing.Name;
        _icon = Existing.Icon ?? string.Empty;
        _description = Existing.Description ?? string.Empty;
        _enabled = Existing.Enabled;
        _exposeToHa = Existing.ExposeToHa;
        _applyMode = Existing.ApplyMode;
        _fallback = Existing.FallbackToRestart;
        _revision = Existing.Revision;
        Fill(Existing.Settings ?? new GHelperProfileSettings(), Existing.ExtraConfig);
    }

    private static string Choice(int? value) => value is { } number ? GHelperText.Number(number) : string.Empty;

    private static int? Chosen(string value)
    {
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    private static string? TextOrNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void Fill(GHelperProfileSettings settings, IReadOnlyDictionary<string, JsonElement>? extras)
    {
        _performanceMode = Choice(settings.PerformanceMode);
        _gpuMode = settings.GpuMode ?? string.Empty;
        _chargeLimit = settings.ChargeLimitPercent;
        _refreshRate = settings.RefreshRateHz;
        _sustained = settings.PowerLimits?.SustainedWatts;
        _slow = settings.PowerLimits?.SlowWatts;
        _fast = settings.PowerLimits?.FastWatts;
        _cpu = settings.PowerLimits?.CpuWatts;
        _keyboardBrightness = Choice(settings.KeyboardBrightness);
        _keyboardMode = Choice(settings.KeyboardMode);
        _keyboardColor = settings.KeyboardColor ?? string.Empty;
        _keyboardSpeed = Choice(settings.KeyboardSpeed);
        _extra = extras is { Count: > 0 } ? GHelperText.FormatJson(extras) : string.Empty;
    }

    /// <summary>The modes of the firmware and the custom mode that is set, because only G-Helper knows which custom modes exist.</summary>
    private IEnumerable<int> PerformanceModeOptions()
    {
        IEnumerable<int> modes = Enumerable.Range(0, GHelperNames.MaxFirmwarePerformanceMode + 1);
        return Chosen(_performanceMode) is { } current && current > GHelperNames.MaxFirmwarePerformanceMode ? modes.Append(current) : modes;
    }

    private IEnumerable<int> KeyboardModeOptions()
    {
        return Chosen(_keyboardMode) is { } current && Array.IndexOf(GHelperText.KeyboardModes, current) < 0
            ? GHelperText.KeyboardModes.Append(current)
            : GHelperText.KeyboardModes;
    }

    private async Task CaptureAsync()
    {
        _validationMessage = null;
        _saveError = null;
        _captured = false;
        _capturing = true;
        try
        {
            GHelperConfigSnapshot snapshot = await Api.GetGHelperConfigAsync();
            Fill(snapshot.Settings, snapshot.ExtraConfig);
            _captured = true;
        }
        catch (ApiException exception)
        {
            _saveError = exception;
        }
        finally
        {
            _capturing = false;
        }
    }

    private void Cancel() => MudDialog.Cancel();

    private async Task SaveAsync()
    {
        _validationMessage = null;
        _saveError = null;

        if (Build() is not { } document)
        {
            return;
        }

        _saving = true;
        try
        {
            GHelperProfileDocument saved = await Api.PutGHelperProfileAsync(document);
            MudDialog.Close(DialogResult.Ok(saved));
        }
        catch (ApiException exception)
        {
            _saveError = exception;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Builds the document from the fields; null after setting the message that says what is wrong.</summary>
    private GHelperProfileDocument? Build()
    {
        if (TextOrNull(_id) is not { } id || TextOrNull(_name) is not { } name)
        {
            _validationMessage = L["GHelper.Validation.Required"];
            return null;
        }

        var settings = new GHelperProfileSettings(Chosen(_performanceMode), ChargeLimitPercent: _chargeLimit);
        IReadOnlyDictionary<string, JsonElement>? extras = null;
        if (!IsLive)
        {
            bool hasLimits = _sustained is not null || _slow is not null || _fast is not null || _cpu is not null;
            if (hasLimits && (_sustained is null || settings.PerformanceMode is null))
            {
                _validationMessage = L["GHelper.Validation.PowerLimits"];
                return null;
            }

            settings = settings with
            {
                GpuMode = TextOrNull(_gpuMode),
                RefreshRateHz = _refreshRate,
                PowerLimits = _sustained is { } sustained ? new GHelperPowerLimits(sustained, _slow, _fast, _cpu) : null,
                KeyboardBrightness = Chosen(_keyboardBrightness),
                KeyboardMode = Chosen(_keyboardMode),
                KeyboardColor = TextOrNull(_keyboardColor),
                KeyboardSpeed = Chosen(_keyboardSpeed),
            };
            try
            {
                extras = GHelperText.ParseJson(_extra);
            }
            catch (JsonException exception)
            {
                _validationMessage = L.Format("GHelper.Validation.Json", exception.Message);
                return null;
            }
        }

        if (settings.IsEmpty && extras is null)
        {
            _validationMessage = L["GHelper.Validation.Empty"];
            return null;
        }

        return new GHelperProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            name,
            settings.IsEmpty ? null : settings,
            extras,
            _applyMode,
            _fallback,
            _enabled,
            _exposeToHa,
            TextOrNull(_description),
            TextOrNull(_icon),
            _revision);
    }
}
