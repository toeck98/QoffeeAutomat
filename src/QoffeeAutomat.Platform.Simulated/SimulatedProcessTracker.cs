using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Core.Metrics.Custom;

namespace QoffeeAutomat.Platform.Simulated;

/// <summary>
/// Deterministic in-memory table of running process names for <see cref="SimulatedPlatform"/> (D-052, T721).
/// Starting an app via <see cref="SimulatedSessionBridge"/> or <see cref="SimulatedElevatedLauncher"/> records it
/// here, <c>process.stop</c> removes it, and <see cref="IProcessNameSource"/> consumers (including
/// <c>process_running</c> sensors and <c>app.&lt;id&gt;.running</c>) observe the exact same state.
/// </summary>
public sealed class SimulatedProcessTracker : IProcessNameSource
{
    private readonly object _gate = new();
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Marks a process as running by its executable path or bare process name.</summary>
    /// <param name="fileNameOrName">The executable path or process name; directory and trailing <c>.exe</c> are stripped.</param>
    public void MarkStarted(string fileNameOrName)
    {
        string normalized = AppNames.EffectiveProcessName(fileNameOrName, null);
        if (normalized.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _running.Add(normalized);
        }
    }

    /// <summary>Marks a process as stopped and returns how many entries were removed (0 or 1).</summary>
    /// <param name="processName">The process name; trailing <c>.exe</c> is stripped.</param>
    /// <returns>1 if the process was running and is now stopped; otherwise 0.</returns>
    public int MarkStopped(string processName)
    {
        string normalized = AppNames.EffectiveProcessName(null, processName);
        if (normalized.Length == 0)
        {
            return 0;
        }

        lock (_gate)
        {
            return _running.Remove(normalized) ? 1 : 0;
        }
    }

    /// <summary>Tells whether a process is currently marked as running.</summary>
    /// <param name="processName">The process name (with or without <c>.exe</c>).</param>
    /// <returns>True when running.</returns>
    public bool IsRunning(string processName)
    {
        string normalized = AppNames.EffectiveProcessName(null, processName);
        if (normalized.Length == 0)
        {
            return false;
        }

        lock (_gate)
        {
            return _running.Contains(normalized);
        }
    }

    /// <summary>Removes all tracked processes.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _running.Clear();
        }
    }

    /// <inheritdoc />
    public IReadOnlySet<string> GetRunningProcessNames()
    {
        lock (_gate)
        {
            return new HashSet<string>(_running, StringComparer.OrdinalIgnoreCase);
        }
    }
}
