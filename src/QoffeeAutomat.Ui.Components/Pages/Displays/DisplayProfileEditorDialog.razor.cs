using Microsoft.AspNetCore.Components;
using MudBlazor;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;

namespace QoffeeAutomat.Ui.Components.Pages.Displays;

/// <summary>Code-behind of <see cref="DisplayProfileEditorDialog"/> (PLAN.md S11, D-054, T727).</summary>
public partial class DisplayProfileEditorDialog
{
    private const string HdrUnchanged = "unchanged";
    private const string HdrOn = "on";
    private const string HdrOff = "off";

    private static readonly int[] DpiOptions = [100, 125, 150, 175, 200, 225, 250, 300];

    [Inject]
    private IAgentApi Api { get; set; } = null!;

    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    /// <summary>Existing profile to edit, or null when creating a new profile.</summary>
    [Parameter]
    public DisplayProfileDocument? Existing { get; set; }

    /// <summary>Initial monitors (e.g. from the live snapshot) when creating a new profile.</summary>
    [Parameter]
    public IReadOnlyList<DisplayMonitorConfig>? InitialMonitors { get; set; }

    private bool _isEdit;
    private string _id = string.Empty;
    private string _name = string.Empty;
    private string _icon = DisplayNames.DefaultIcon;
    private string _description = string.Empty;
    private bool _enabled = true;
    private bool _exposeToHa = true;
    private int? _revision;
    private List<MonitorDraft> _monitors = [];
    private string? _selectedDevicePath;
    private bool _saving;
    private string? _validationMessage;
    private ApiException? _saveError;

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        if (Existing is not null)
        {
            _isEdit = true;
            _id = Existing.Id;
            _name = Existing.Name;
            _icon = Existing.Icon ?? string.Empty;
            _description = Existing.Description ?? string.Empty;
            _enabled = Existing.Enabled;
            _exposeToHa = Existing.ExposeToHa;
            _revision = Existing.Revision;
            _monitors = [.. Existing.Monitors.Select(MonitorDraft.From)];
        }
        else
        {
            IReadOnlyList<DisplayMonitorConfig> source = InitialMonitors ?? [];
            _monitors = [.. source.Select(MonitorDraft.From)];
        }

        _selectedDevicePath = _monitors.FirstOrDefault()?.DevicePath;
    }

    private void SelectMonitor(DisplayMonitorConfig monitor)
    {
        _selectedDevicePath = monitor.DevicePath;
    }

    private void SetEnabled(MonitorDraft monitor, bool enabled)
    {
        monitor.Enabled = enabled;
        if (!enabled)
        {
            monitor.Primary = false;
            return;
        }

        // A monitor that is switched on must not cover another one, or Windows refuses the whole topology: it moves to the right edge.
        if (_monitors.Any(other => !ReferenceEquals(other, monitor) && other.Enabled && Overlaps(other, monitor)))
        {
            monitor.X = _monitors.Where(other => !ReferenceEquals(other, monitor) && other.Enabled).Max(other => other.X + other.FootprintWidth);
            monitor.Y = 0;
        }

        if (!_monitors.Any(m => m.Enabled && m.Primary))
        {
            SetPrimary(monitor);
        }
    }

    /// <summary>
    /// Makes a monitor the primary one. Windows puts the primary monitor at 0,0, so the whole layout is moved by its position: the monitors
    /// keep their places relative to each other instead of the new primary one landing on top of the old one.
    /// </summary>
    private void SetPrimary(MonitorDraft target)
    {
        int dx = target.X;
        int dy = target.Y;
        foreach (MonitorDraft monitor in _monitors)
        {
            monitor.Primary = ReferenceEquals(monitor, target);
            monitor.X -= dx;
            monitor.Y -= dy;
        }
    }

    private static bool Overlaps(MonitorDraft a, MonitorDraft b)
    {
        return a.X < b.X + b.FootprintWidth && b.X < a.X + a.FootprintWidth
            && a.Y < b.Y + b.FootprintHeight && b.Y < a.Y + a.FootprintHeight;
    }

    private IReadOnlyList<DisplayMonitorConfig> BuildMonitors()
    {
        return [.. _monitors.Select(m => m.ToConfig())];
    }

    private void Cancel() => MudDialog.Cancel();

    private async Task SaveAsync()
    {
        _validationMessage = null;
        _saveError = null;

        string id = _id.Trim();
        string name = _name.Trim();
        if (id.Length == 0 || name.Length == 0)
        {
            _validationMessage = L["Displays.Validation.Required"];
            return;
        }

        IReadOnlyList<DisplayMonitorConfig> monitors = BuildMonitors();
        if (monitors.Count == 0 || !monitors.Any(m => m.Enabled))
        {
            _validationMessage = L["Displays.Validation.OneEnabled"];
            return;
        }

        if (monitors.Count(m => m.Enabled && m.Primary) != 1)
        {
            _validationMessage = L["Displays.Validation.OnePrimary"];
            return;
        }

        var document = new DisplayProfileDocument(
            DocumentSchema.CurrentVersion,
            id,
            name,
            monitors,
            Enabled: _enabled,
            ExposeToHa: _exposeToHa,
            Description: string.IsNullOrWhiteSpace(_description) ? null : _description.Trim(),
            Icon: string.IsNullOrWhiteSpace(_icon) ? null : _icon.Trim(),
            Revision: _revision);

        _saving = true;
        try
        {
            DisplayProfileDocument saved = await Api.PutDisplayProfileAsync(document);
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

    private sealed class MonitorDraft
    {
        public string DevicePath { get; set; } = string.Empty;

        public string FriendlyName { get; set; } = string.Empty;

        public uint TargetId { get; set; }

        public ushort EdidManufacturerId { get; set; }

        public ushort EdidProductCodeId { get; set; }

        public bool Enabled { get; set; }

        public bool Primary { get; set; }

        public int X { get; set; }

        public int Y { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        public double RefreshRateHz { get; set; }

        public int Rotation { get; set; }

        public int? DpiScalePercent { get; set; }

        public string HdrChoice { get; set; } = HdrUnchanged;

        public int? CloneGroup { get; set; }

        public int FootprintWidth => DisplayGeometry.Footprint(Width, Height, Rotation).Width;

        public int FootprintHeight => DisplayGeometry.Footprint(Width, Height, Rotation).Height;

        public static MonitorDraft From(DisplayMonitorConfig config)
        {
            return new MonitorDraft
            {
                DevicePath = config.DevicePath,
                FriendlyName = config.FriendlyName,
                TargetId = config.TargetId,
                EdidManufacturerId = config.EdidManufacturerId,
                EdidProductCodeId = config.EdidProductCodeId,
                Enabled = config.Enabled,
                Primary = config.Primary,
                X = config.X,
                Y = config.Y,
                Width = config.Width,
                Height = config.Height,
                RefreshRateHz = config.RefreshRateHz,
                Rotation = config.Rotation,
                DpiScalePercent = config.DpiScalePercent,
                HdrChoice = config.HdrEnabled switch
                {
                    true => HdrOn,
                    false => HdrOff,
                    null => HdrUnchanged,
                },
                CloneGroup = config.CloneGroup,
            };
        }

        public DisplayMonitorConfig ToConfig()
        {
            bool? hdr = HdrChoice switch
            {
                HdrOn => true,
                HdrOff => false,
                _ => null,
            };

            return new DisplayMonitorConfig(
                DevicePath,
                FriendlyName,
                TargetId,
                EdidManufacturerId,
                EdidProductCodeId,
                Enabled,
                Enabled && Primary,
                X,
                Y,
                Width,
                Height,
                RefreshRateHz,
                Rotation,
                DpiScalePercent,
                hdr,
                CloneGroup);
        }
    }
}
