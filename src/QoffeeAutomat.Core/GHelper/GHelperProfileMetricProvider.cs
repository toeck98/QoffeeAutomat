using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// Reports the active G-Helper profile as the enum metric <c>ghelper.profile</c> (PLAN.md S06, D-058, T728): the id of the enabled profile that
/// is in effect, or <c>custom</c>. The metric exists while at least one enabled profile is exposed to Home Assistant and the platform can work
/// with G-Helper; it has no value while the configuration of G-Helper cannot be read. It polls to notice changes made in G-Helper, and the host
/// connects <see cref="GHelperProfileEngine.StateChanged"/> to <c>MetricEngine.RequestSample</c>, so a switch is seen at once.
/// </summary>
public sealed class GHelperProfileMetricProvider : IDynamicMetricProvider, IDisposable
{
    /// <summary>Default polling interval in seconds for detecting changes that QoffeeAutomat did not make.</summary>
    public const double DefaultIntervalSeconds = 15;

    private readonly GHelperProfileEngine _profiles;

    /// <summary>Creates the provider.</summary>
    /// <param name="profiles">The G-Helper profile engine.</param>
    public GHelperProfileMetricProvider(GHelperProfileEngine profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        _profiles = profiles;
        _profiles.ProfilesChanged += OnProfilesChanged;
    }

    /// <inheritdoc />
    public event EventHandler? DescriptorsChanged;

    /// <inheritdoc />
    public IReadOnlyList<MetricDescriptor> Describe()
    {
        IReadOnlyList<string> options = GHelperProfileCommands.Options(_profiles.Profiles);
        if (!_profiles.Supported || options.Count == 0)
        {
            return [];
        }

        return
        [
            new MetricDescriptor(
                GHelperNames.MetricId,
                "G-Helper profile",
                "sensor",
                "enum",
                Icon: GHelperNames.DefaultIcon,
                Options: [.. options, GHelperNames.CustomProfileValue],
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
        if (metricIds.Contains(GHelperNames.MetricId, StringComparer.Ordinal))
        {
            string? active = await _profiles.GetActiveProfileValueAsync(cancellationToken).ConfigureAwait(false);

            // A profile that is active but not exposed is no option of the metric.
            values[GHelperNames.MetricId] = active is null || GHelperProfileCommands.Options(_profiles.Profiles).Contains(active, StringComparer.Ordinal)
                ? active
                : GHelperNames.CustomProfileValue;
        }

        return values;
    }

    /// <summary>Stops following the G-Helper profile engine.</summary>
    public void Dispose()
    {
        _profiles.ProfilesChanged -= OnProfilesChanged;
    }

    private void OnProfilesChanged(object? sender, EventArgs e)
    {
        DescriptorsChanged?.Invoke(this, EventArgs.Empty);
    }
}
