using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Metrics.Custom;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Apps;

/// <summary>
/// Reports the live running state of every enabled managed application as the binary metric
/// <c>app.&lt;id&gt;.running</c> (PLAN.md S06, D-052, T721, T725). Home Assistant reads it for the running-apps sensor, the
/// central app launcher and the optional dedicated switch of an app. It polls every few seconds to notice external starts and
/// exits, and the host also connects <see cref="AppEngine.StateChanged"/> to <c>MetricEngine.RequestSample</c> so
/// Home Assistant sees start/stop transitions triggered by QoffeeAutomat immediately.
/// </summary>
public sealed class AppMetricProvider : IDynamicMetricProvider, IDisposable
{
    /// <summary>Default polling interval in seconds for detecting external app starts and exits.</summary>
    public const double DefaultIntervalSeconds = 5;

    private readonly AppEngine _apps;
    private readonly IProcessNameSource _processes;

    /// <summary>Creates the provider.</summary>
    /// <param name="apps">The app engine.</param>
    /// <param name="processes">Probes running process names.</param>
    public AppMetricProvider(AppEngine apps, IProcessNameSource processes)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(processes);

        _apps = apps;
        _processes = processes;
        _apps.AppsChanged += OnAppsChanged;
    }

    /// <inheritdoc />
    public event EventHandler? DescriptorsChanged;

    /// <inheritdoc />
    public IReadOnlyList<MetricDescriptor> Describe()
    {
        return
        [
            .. _apps.Apps
                .Where(app => app.Enabled)
                .Select(app => new MetricDescriptor(
                    AppNames.MetricId(app.Id),
                    app.Name,
                    "binary_sensor",
                    "bool",
                    DeviceClass: "running",
                    Icon: app.Icon ?? AppNames.DefaultIcon,
                    EnabledDefault: true,
                    IntervalSeconds: DefaultIntervalSeconds,
                    Context: "system")),
        ];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<string, object?>> SampleAsync(IReadOnlyCollection<string> metricIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metricIds);
        cancellationToken.ThrowIfCancellationRequested();

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        IReadOnlySet<string>? running = null;

        foreach (string metricId in metricIds)
        {
            if (!AppNames.TryGetMetricAppId(metricId, out string appId))
            {
                continue;
            }

            AppDocument? app = _apps.Find(appId);
            if (app is null || !app.Enabled)
            {
                continue;
            }

            running ??= _processes.GetRunningProcessNames();
            string effectiveName = app.GetEffectiveProcessName();
            values[metricId] = effectiveName.Length > 0 && ProcessNames.IsRunning(running, effectiveName);
        }

        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(values);
    }

    /// <summary>Stops following the app engine.</summary>
    public void Dispose()
    {
        _apps.AppsChanged -= OnAppsChanged;
    }

    private void OnAppsChanged(object? sender, EventArgs e)
    {
        DescriptorsChanged?.Invoke(this, EventArgs.Empty);
    }
}
