using Microsoft.Extensions.Hosting;

namespace QoffeeAutomat.Platform.Windows.Service;

/// <summary>
/// Coordinates the stop of the Windows service with the stop of the host, following the pattern of
/// Microsoft.Extensions.Hosting.WindowsServices. <see cref="QoffeeServiceLifetime"/> uses it; it is a type of its own so
/// that the two stop paths can be tested with a real host, without a service control manager.
/// </summary>
/// <remarks>
/// <para>
/// Stop by the control manager: <see cref="OnControlStop"/> (or <see cref="OnControlShutdown"/>) marks the service stop as
/// started, asks the application to stop and waits until the host reports
/// <see cref="IHostApplicationLifetime.ApplicationStopped"/>; then the control manager is told that the service has stopped.
/// </para>
/// <para>
/// Stop by the application (<see cref="IHostApplicationLifetime.StopApplication"/>): when the host reports
/// <see cref="IHostApplicationLifetime.ApplicationStopped"/>, the service stop delegate (ServiceBase.Stop) is called once. It
/// calls back into <see cref="OnControlStop"/>, which returns at once because the host has already stopped.
/// </para>
/// <para>
/// Nothing waits inside an <see cref="IHostApplicationLifetime.ApplicationStopping"/> callback: the host stops only after
/// all of those callbacks have returned, so a wait there for the stopped host lasts until the shutdown timeout.
/// </para>
/// </remarks>
public sealed class ServiceStopCoordinator : IDisposable
{
    private const int NotStarted = 0;
    private const int Started = 1;

    private readonly TaskCompletionSource _hostStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly IHostApplicationLifetime _application;
    private readonly TimeSpan _shutdownTimeout;
    private readonly Action _stopService;
    private CancellationTokenRegistration _stoppedRegistration;
    private int _serviceStop;
    private bool _attached;
    private bool _disposed;

    /// <summary>Creates the coordinator.</summary>
    /// <param name="application">The lifetime of the host.</param>
    /// <param name="shutdownTimeout">How long a stop of the control manager waits for the host at most.</param>
    /// <param name="stopService">Reports the service as stopped to the control manager (ServiceBase.Stop); called when the application stops by itself.</param>
    public ServiceStopCoordinator(IHostApplicationLifetime application, TimeSpan shutdownTimeout, Action stopService)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(stopService);

        _application = application;
        _shutdownTimeout = shutdownTimeout;
        _stopService = stopService;
    }

    /// <summary>Whether the host has reported <see cref="IHostApplicationLifetime.ApplicationStopped"/> (or the coordinator was disposed).</summary>
    public bool HostStopped => _hostStopped.Task.IsCompleted;

    /// <summary>Starts to follow <see cref="IHostApplicationLifetime.ApplicationStopped"/>. Further calls do nothing.</summary>
    public void Attach()
    {
        lock (_gate)
        {
            if (_attached || _disposed)
            {
                return;
            }

            _attached = true;
            _stoppedRegistration = _application.ApplicationStopped.Register(OnApplicationStopped);
        }
    }

    /// <summary>Handles the stop control of the control manager (OnStop). Safe to call more than once and after <see cref="Dispose"/>.</summary>
    /// <returns>True when the host stopped (or the coordinator was disposed) within the shutdown timeout.</returns>
    public bool OnControlStop() => StopHost(announce: null);

    /// <summary>Handles the shutdown control of the control manager (OnShutdown).</summary>
    /// <param name="announceShutdown">Runs before the application is asked to stop (it tells the clients about the shutdown).</param>
    /// <returns>True when the host stopped (or the coordinator was disposed) within the shutdown timeout.</returns>
    public bool OnControlShutdown(Action announceShutdown)
    {
        ArgumentNullException.ThrowIfNull(announceShutdown);
        return StopHost(announceShutdown);
    }

    /// <summary>Stops following the host and releases every waiting stop. Safe to call more than once.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _stoppedRegistration.Dispose();
        _hostStopped.TrySetResult();
    }

    private bool StopHost(Action? announce)
    {
        // From here on the control manager knows about the stop; ApplicationStopped must not start a second one.
        Interlocked.Exchange(ref _serviceStop, Started);

        announce?.Invoke();
        if (!_hostStopped.Task.IsCompleted)
        {
            _application.StopApplication();
        }

        return _hostStopped.Task.Wait(_shutdownTimeout);
    }

    private void OnApplicationStopped()
    {
        _hostStopped.TrySetResult();

        // The application stopped by itself: tell the control manager. ServiceBase.Stop calls OnStop, which returns at once now.
        if (Interlocked.CompareExchange(ref _serviceStop, Started, NotStarted) == NotStarted)
        {
            _stopService();
        }
    }
}
