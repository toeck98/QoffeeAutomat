using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Windows.Service;

namespace QoffeeAutomat.Platform.Windows.Tests.Service;

/// <summary>
/// The stop of the Windows service (<see cref="QoffeeServiceLifetime"/> through <see cref="ServiceStopCoordinator"/>), run
/// against a real host. The control manager is played by a dedicated thread, ServiceBase.Stop by a delegate that calls
/// back into <see cref="ServiceStopCoordinator.OnControlStop"/> like ServiceBase does with OnStop.
/// </summary>
[Trait("Category", "Service")]
public sealed class QoffeeServiceLifetimeTests
{
    /// <summary>The shutdown timeout of the host, as in production; no test may wait that long.</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a test waits for a step; well below <see cref="ShutdownTimeout"/>.</summary>
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_stop_of_the_control_manager_returns_right_after_the_host_has_stopped_and_not_before()
    {
        var hosted = new GatedHostedService();
        using IHost host = BuildHost(hosted);
        IHostApplicationLifetime application = host.Services.GetRequiredService<IHostApplicationLifetime>();
        int serviceStops = 0;
        using var coordinator = new ServiceStopCoordinator(application, ShutdownTimeout, () => Interlocked.Increment(ref serviceStops));
        coordinator.Attach();
        await host.StartAsync();
        Task shutdown = host.WaitForShutdownAsync();

        bool stoppedWhenReturned = false;
        var watch = Stopwatch.StartNew();
        Task<bool> control = OnControlThread(() =>
        {
            bool result = coordinator.OnControlStop();
            stoppedWhenReturned = application.ApplicationStopped.IsCancellationRequested;
            return result;
        });

        // The host is stopping its services; ApplicationStopped cannot have come yet, so the control stop must still wait.
        await hosted.Stopping.WaitAsync(StepTimeout);
        Assert.False(control.IsCompleted);
        Assert.False(coordinator.HostStopped);

        hosted.Release();
        Assert.True(await control.WaitAsync(StepTimeout));
        watch.Stop();

        Assert.True(stoppedWhenReturned);
        Assert.True(watch.Elapsed < StepTimeout, $"The stop took {watch.Elapsed}.");
        await shutdown.WaitAsync(StepTimeout);

        // The control manager started the stop, so the service is not stopped a second time.
        Assert.Equal(0, Volatile.Read(ref serviceStops));
    }

    [Fact]
    public async Task A_shutdown_announces_the_shutdown_first_then_stops_the_application_and_waits_for_the_host()
    {
        var hosted = new GatedHostedService();
        using IHost host = BuildHost(hosted);
        IHostApplicationLifetime application = host.Services.GetRequiredService<IHostApplicationLifetime>();
        int serviceStops = 0;
        using var coordinator = new ServiceStopCoordinator(application, ShutdownTimeout, () => Interlocked.Increment(ref serviceStops));
        coordinator.Attach();
        await host.StartAsync();
        Task shutdown = host.WaitForShutdownAsync();

        var power = new WindowsPowerEvents();
        var order = new ConcurrentQueue<string>();
        power.PowerChanged += (_, e) => order.Enqueue(
            $"{e.Kind} (stopping: {application.ApplicationStopping.IsCancellationRequested})");
        application.ApplicationStopping.Register(() => order.Enqueue("stopping"));

        bool stoppedWhenReturned = false;
        Task<bool> control = OnControlThread(() =>
        {
            bool result = coordinator.OnControlShutdown(power.HandleShutdown);
            stoppedWhenReturned = application.ApplicationStopped.IsCancellationRequested;
            return result;
        });

        await hosted.Stopping.WaitAsync(StepTimeout);
        Assert.False(control.IsCompleted);

        hosted.Release();
        Assert.True(await control.WaitAsync(StepTimeout));
        await shutdown.WaitAsync(StepTimeout);

        string[] expected = [$"{PowerEventKind.Shutdown} (stopping: False)", "stopping"];
        Assert.Equal(expected, order.ToArray());
        Assert.True(stoppedWhenReturned);
        Assert.Equal(0, Volatile.Read(ref serviceStops));
    }

    [Fact]
    public async Task A_stop_of_the_application_does_not_deadlock_and_stops_the_service_exactly_once()
    {
        var hosted = new GatedHostedService();
        hosted.Release();
        using IHost host = BuildHost(hosted);
        IHostApplicationLifetime application = host.Services.GetRequiredService<IHostApplicationLifetime>();

        int serviceStops = 0;
        bool nestedStopReturned = false;
        ServiceStopCoordinator? nested = null;
        using var coordinator = new ServiceStopCoordinator(application, ShutdownTimeout, () =>
        {
            // ServiceBase.Stop calls OnStop; it must find the host stopped and return at once.
            Interlocked.Increment(ref serviceStops);
            nestedStopReturned = nested!.OnControlStop();
        });
        nested = coordinator;
        coordinator.Attach();
        await host.StartAsync();
        Task shutdown = host.WaitForShutdownAsync();

        var watch = Stopwatch.StartNew();
        application.StopApplication();
        application.StopApplication();
        await shutdown.WaitAsync(StepTimeout);
        watch.Stop();

        Assert.True(watch.Elapsed < StepTimeout, $"The stop took {watch.Elapsed}.");
        Assert.Equal(1, Volatile.Read(ref serviceStops));
        Assert.True(nestedStopReturned);
        Assert.True(coordinator.HostStopped);

        // A stop control that arrives afterwards returns at once and does not stop the service again.
        Assert.True(await OnControlThread(coordinator.OnControlStop).WaitAsync(StepTimeout));
        Assert.Equal(1, Volatile.Read(ref serviceStops));
    }

    [Fact]
    public async Task Repeated_stops_and_disposes_are_idempotent_and_do_not_throw()
    {
        var hosted = new GatedHostedService();
        hosted.Release();
        using IHost host = BuildHost(hosted);
        IHostApplicationLifetime application = host.Services.GetRequiredService<IHostApplicationLifetime>();
        int serviceStops = 0;
        var coordinator = new ServiceStopCoordinator(application, ShutdownTimeout, () => Interlocked.Increment(ref serviceStops));
        coordinator.Attach();
        coordinator.Attach();
        await host.StartAsync();
        Task shutdown = host.WaitForShutdownAsync();

        Assert.True(await OnControlThread(coordinator.OnControlStop).WaitAsync(StepTimeout));
        Assert.True(await OnControlThread(coordinator.OnControlStop).WaitAsync(StepTimeout));
        await shutdown.WaitAsync(StepTimeout);

        coordinator.Dispose();
        coordinator.Dispose();
        Assert.True(await OnControlThread(coordinator.OnControlStop).WaitAsync(StepTimeout));
        Assert.True(await OnControlThread(() => coordinator.OnControlShutdown(() => { })).WaitAsync(StepTimeout));
        coordinator.Attach();

        Assert.Equal(0, Volatile.Read(ref serviceStops));
    }

    [Fact]
    public async Task Dispose_releases_a_stop_of_the_control_manager_when_the_host_never_reports_stopped()
    {
        var hosted = new GatedHostedService();
        using IHost host = BuildHost(hosted);
        IHostApplicationLifetime application = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var coordinator = new ServiceStopCoordinator(application, ShutdownTimeout, () => { });
        coordinator.Attach();
        await host.StartAsync();

        // Nobody stops the host after ApplicationStopping, so ApplicationStopped never comes.
        Task<bool> control = OnControlThread(coordinator.OnControlStop);
        await WaitUntilAsync(() => application.ApplicationStopping.IsCancellationRequested);
        Assert.False(control.IsCompleted);

        coordinator.Dispose();
        Assert.True(await control.WaitAsync(StepTimeout));

        hosted.Release();
        await host.StopAsync();
    }

    private static IHost BuildHost(GatedHostedService hosted)
    {
        return new HostBuilder()
            .ConfigureServices(services =>
            {
                services.Configure<HostOptions>(options => options.ShutdownTimeout = ShutdownTimeout);
                services.AddSingleton<IHostLifetime, InertHostLifetime>();
                services.AddSingleton<IHostedService>(hosted);
            })
            .Build();
    }

    /// <summary>Runs a call on a thread of its own, as the control manager does with OnStop and OnShutdown.</summary>
    private static Task<bool> OnControlThread(Func<bool> call)
    {
        return Task.Factory.StartNew(call, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < StepTimeout, "The condition did not hold in time.");
            await Task.Delay(10);
        }
    }

    /// <summary>A host lifetime that does nothing, so the tests drive the stop themselves.</summary>
    private sealed class InertHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A hosted service whose stop waits until the test releases it.</summary>
    private sealed class GatedHostedService : IHostedService
    {
        private readonly TaskCompletionSource _stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the host has started to stop this service.</summary>
        public Task Stopping => _stopping.Task;

        public void Release() => _release.TrySetResult();

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _stopping.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
