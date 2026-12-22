using System.ServiceProcess;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QoffeeAutomat.Platform.Windows.Sessions;

namespace QoffeeAutomat.Platform.Windows.Service;

/// <summary>
/// The host lifetime of the agent when it runs as a Windows service. It does what the lifetime of
/// Microsoft.Extensions.Hosting.WindowsServices does (start and stop follow the control manager, stop waits for the
/// host to shut down) and additionally subscribes to power and session change notifications and forwards them to
/// <see cref="WindowsPowerEvents"/> and <see cref="WindowsSessionMonitor"/> (PLAN.md S11). A shutdown is announced
/// before the host stops, so the QoffeeLink clients get <c>bye</c> with the reason <c>shutdown</c> or <c>restart</c>.
/// </summary>
/// <remarks>
/// The stop is coordinated by <see cref="ServiceStopCoordinator"/>: a stop of the control manager waits for
/// <see cref="IHostApplicationLifetime.ApplicationStopped"/> and returns right after it, and a stop of the application
/// reports the service as stopped once the host has stopped. Nothing waits inside an
/// <see cref="IHostApplicationLifetime.ApplicationStopping"/> callback, which used to hold the stop for the whole
/// shutdown timeout.
/// </remarks>
public sealed class QoffeeServiceLifetime : ServiceBase, IHostLifetime
{
    /// <summary>How long <see cref="Dispose(bool)"/> waits for the service control thread to end.</summary>
    private static readonly TimeSpan ControlThreadExitTimeout = TimeSpan.FromSeconds(5);

    private readonly TaskCompletionSource<object?> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ServiceStopCoordinator _stop;
    private readonly WindowsPowerEvents _power;
    private readonly WindowsSessionMonitor _session;
    private readonly WindowsSessionManager _sessionHosts;
    private Thread? _controlThread;
    private int _disposed;

    /// <summary>Creates the lifetime.</summary>
    /// <param name="application">Stops the application when the control manager asks.</param>
    /// <param name="hostOptions">The shutdown timeout.</param>
    /// <param name="serviceOptions">The service name.</param>
    /// <param name="power">Receives power notifications.</param>
    /// <param name="session">Receives session change notifications.</param>
    /// <param name="sessionHosts">Starts and stops the SessionHosts when users log on and off (T302).</param>
    public QoffeeServiceLifetime(
        IHostApplicationLifetime application,
        IOptions<HostOptions> hostOptions,
        IOptions<QoffeeServiceOptions> serviceOptions,
        WindowsPowerEvents power,
        WindowsSessionMonitor session,
        WindowsSessionManager sessionHosts)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(hostOptions);
        ArgumentNullException.ThrowIfNull(serviceOptions);
        ArgumentNullException.ThrowIfNull(power);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(sessionHosts);

        _stop = new ServiceStopCoordinator(application, hostOptions.Value.ShutdownTimeout, Stop);
        _power = power;
        _session = session;
        _sessionHosts = sessionHosts;

        ServiceName = serviceOptions.Value.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
        CanHandleSessionChangeEvent = true;

        // The Microsoft.Extensions.Logging.EventLog provider writes the log; the automatic entries of ServiceBase would duplicate it.
        AutoLog = false;
    }

    /// <inheritdoc />
    public Task WaitForStartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.Register(() => _started.TrySetCanceled(cancellationToken));

        // Releases a waiting stop of the control manager once the host has stopped, and reports the service as stopped
        // when the application stopped by itself.
        _stop.Attach();

        var thread = new Thread(RunService) { IsBackground = true, Name = "QoffeeAutomat service control" };
        _controlThread = thread;
        thread.Start();
        return _started.Task;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        // Nothing to do here. A stop of the control manager already waits for ApplicationStopped, and a stop of the
        // application reports the service as stopped from ApplicationStopped (ServiceStopCoordinator). Starting
        // ServiceBase.Stop here would only run another OnStop that waits for the host.
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void OnStart(string[] args)
    {
        _started.TrySetResult(null);
        base.OnStart(args);
    }

    /// <inheritdoc />
    protected override void OnStop()
    {
        // Called by the control manager, or by ServiceBase.Stop after the application stopped by itself (then it returns at once).
        _stop.OnControlStop();
        base.OnStop();
    }

    /// <inheritdoc />
    protected override void OnShutdown()
    {
        // First tell the clients (bye, flushed), then stop the host and wait until it has stopped.
        _stop.OnControlShutdown(_power.HandleShutdown);
        base.OnShutdown();
    }

    /// <inheritdoc />
    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        _power.Handle(powerStatus);
        return true;
    }

    /// <inheritdoc />
    protected override void OnSessionChange(SessionChangeDescription changeDescription)
    {
        // The monitor first, so that the user is known when the SessionHost of the session connects.
        _session.Handle(changeDescription.Reason, changeDescription.SessionId);
        _sessionHosts.Handle(changeDescription.Reason, changeDescription.SessionId);
        base.OnSessionChange(changeDescription);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            // Releases a stop of the control manager that still waits, also when ApplicationStopped never came.
            _stop.Dispose();

            // Let the control thread report the stop and leave the dispatcher before ServiceBase frees its state.
            Thread? thread = _controlThread;
            if (thread is not null && thread != Thread.CurrentThread && thread.IsAlive)
            {
                thread.Join(ControlThreadExitTimeout);
            }
        }

        base.Dispose(disposing);
    }

    private void RunService()
    {
        try
        {
            Run(this);
            _started.TrySetException(new InvalidOperationException("The service stopped without starting."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _started.TrySetException(exception);
        }
    }
}

/// <summary>The settings of <see cref="QoffeeServiceLifetime"/>.</summary>
public sealed class QoffeeServiceOptions
{
    /// <summary>The service name that the control manager knows the process by.</summary>
    public string ServiceName { get; set; } = ServiceDefaults.Name;
}
