using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Displays;

/// <summary>
/// Reports the active display profile as the enum metric <c>display.profile</c> (PLAN.md S06, D-054, T727): the id of the enabled profile
/// that matches the live topology, or <c>custom</c>. The metric exists while at least one enabled profile is exposed to Home Assistant and
/// the platform can change displays. It polls every few seconds to notice changes made in Windows, and the host also connects
/// <see cref="DisplayProfileEngine.StateChanged"/> to <c>MetricEngine.RequestSample</c> so Home Assistant sees a switch at once.
/// </summary>
public sealed class DisplayProfileMetricProvider : IDynamicMetricProvider, IDisposable
{
    /// <summary>Default polling interval in seconds for detecting display changes that QoffeeAutomat did not make.</summary>
    public const double DefaultIntervalSeconds = 10;

    private readonly DisplayProfileEngine _displays;

    /// <summary>Creates the provider.</summary>
    /// <param name="displays">The display profile engine.</param>
    public DisplayProfileMetricProvider(DisplayProfileEngine displays)
    {
        ArgumentNullException.ThrowIfNull(displays);

        _displays = displays;
        _displays.ProfilesChanged += OnProfilesChanged;
    }

    /// <inheritdoc />
    public event EventHandler? DescriptorsChanged;

    /// <inheritdoc />
    public IReadOnlyList<MetricDescriptor> Describe()
    {
        IReadOnlyList<string> options = DisplayProfileCommands.Options(_displays.Profiles);
        if (!_displays.Supported || options.Count == 0)
        {
            return [];
        }

        return
        [
            new MetricDescriptor(
                DisplayNames.MetricId,
                "Display profile",
                "sensor",
                "enum",
                Icon: DisplayNames.DefaultIcon,
                Options: [.. options, DisplayNames.CustomProfileValue],
                EnabledDefault: true,
                IntervalSeconds: DefaultIntervalSeconds,
                Context: "system"),
        ];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, object?>> SampleAsync(IReadOnlyCollection<string> metricIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metricIds);

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (metricIds.Contains(DisplayNames.MetricId, StringComparer.Ordinal))
        {
            values[DisplayNames.MetricId] = await _displays.GetActiveProfileValueAsync(cancellationToken).ConfigureAwait(false);
        }

        return values;
    }

    /// <summary>Stops following the display profile engine.</summary>
    public void Dispose()
    {
        _displays.ProfilesChanged -= OnProfilesChanged;
    }

    private void OnProfilesChanged(object? sender, EventArgs e)
    {
        DescriptorsChanged?.Invoke(this, EventArgs.Empty);
    }
}
