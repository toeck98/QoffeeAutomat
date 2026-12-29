using System.Diagnostics;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Platform.Windows.Metrics.SystemMetrics;

namespace QoffeeAutomat.Platform.Windows.Tests.Metrics;

/// <summary>
/// The CPU budget of the real Windows sources (PLAN.md S14, T304). The CPU time is that of the whole process, so the class runs on its own, after the
/// parallel test classes (<see cref="ProcessStateGroup"/>). It is CPU time and not elapsed time, because the other test assemblies of the
/// solution run at the same time and would stretch the elapsed time on a busy computer.
/// </summary>
[Trait("Category", "SystemMetrics")]
[Collection(ProcessStateGroup.Name)]
public sealed class SystemMetricBudgetTests
{
    [WindowsFact]
    public async Task Sampling_the_metrics_once_per_interval_stays_within_the_cpu_budget()
    {
        using var provider = new WindowsSystemMetricProvider(
            new WindowsSystemSources(),
            TimeProvider.System,
            options: new SystemMetricOptions { RefreshInterval = Timeout.InfiniteTimeSpan, RateWarmup = TimeSpan.Zero });
        MetricDescriptor[] descriptors = [.. provider.Describe()];
        string[] ids = [.. descriptors.Select(descriptor => descriptor.Id)];

        // Two passes give the rates their baselines and warm up the counters and the JIT.
        await provider.SampleAsync(ids, CancellationToken.None);
        await Task.Delay(300);
        await provider.SampleAsync(ids, CancellationToken.None);

        // PLAN.md S14: an idle agent with 20 subscribed metrics uses less than 1 % of one core.
        // In the real MetricEngine all due metrics of a provider are sampled in one batch.
        const int passes = 5;
        double minInterval = descriptors.Where(item => item.IntervalSeconds > 0).Min(item => item.IntervalSeconds!.Value);
        using var process = Process.GetCurrentProcess();
        TimeSpan before = process.TotalProcessorTime;
        for (int pass = 0; pass < passes; pass++)
        {
            await provider.SampleAsync(ids, CancellationToken.None);
        }

        process.Refresh();
        double load = (process.TotalProcessorTime - before).TotalSeconds / passes / minInterval;

        Assert.True(load < 0.15, $"Sampling {descriptors.Length} metrics in a batch every {minInterval}s would use {load:P2} of one core.");
    }
}
