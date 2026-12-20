using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QoffeeAutomat.Agent.Tests.Api;
using QoffeeAutomat.Agent.Updates;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Agent.Tests.Updates;

/// <summary>
/// The configurable automatic installation with its idle guard, the endpoint <c>POST /api/v1/updates/install</c> and the update
/// fields of the tray status (T726).
/// </summary>
[Trait("Category", "Updates")]
public sealed class AutoUpdateTests
{
    [Fact]
    public async Task Nothing_is_installed_while_the_setting_the_check_or_the_platform_support_is_off()
    {
        var updater = new RecordingAgentUpdater();
        var settings = new FakeUpdateSettings { CheckEnabled = true, AutoInstall = false };
        using UpdateChecker checker = KnownRelease(settings);
        using AutoUpdateService service = Service(checker, settings, updater, () => 0);

        Assert.Equal(AutoUpdateOutcome.Disabled, await service.TryInstallAsync(CancellationToken.None));

        // The setting is on, but the update check that finds the release is off.
        settings.AutoInstall = true;
        settings.CheckEnabled = false;
        Assert.Equal(AutoUpdateOutcome.Disabled, await service.TryInstallAsync(CancellationToken.None));

        // Both are on, but this agent cannot update itself.
        settings.CheckEnabled = true;
        using AutoUpdateService unsupported = Service(checker, settings, updater, () => 0, UpdateSamples.Options(supported: false));
        Assert.Equal(AutoUpdateOutcome.Disabled, await unsupported.TryInstallAsync(CancellationToken.None));

        Assert.Equal(0, updater.Calls);
    }

    [Fact]
    public async Task Nothing_is_installed_without_a_newer_release()
    {
        var updater = new RecordingAgentUpdater();
        var settings = new FakeUpdateSettings { AutoInstall = true };
        using UpdateChecker unknown = UpdateSamples.Checker(new FakeReleaseSource(), settings, UpdateSamples.Options());
        using UpdateChecker current = UpdateSamples.Checker(new FakeReleaseSource(), settings, UpdateSamples.Options());
        current.Apply(UpdateSamples.Release(UpdateSamples.InstalledVersion));
        using AutoUpdateService withoutCheck = Service(unknown, settings, updater, () => 0);
        using AutoUpdateService withCurrent = Service(current, settings, updater, () => 0);

        Assert.Equal(AutoUpdateOutcome.UpToDate, await withoutCheck.TryInstallAsync(CancellationToken.None));
        Assert.Equal(AutoUpdateOutcome.UpToDate, await withCurrent.TryInstallAsync(CancellationToken.None));
        Assert.Equal(0, updater.Calls);
    }

    [Fact]
    public async Task A_running_command_defers_the_installation_until_the_agent_is_idle()
    {
        var updater = new RecordingAgentUpdater();
        var settings = new FakeUpdateSettings { AutoInstall = true };
        using UpdateChecker checker = KnownRelease(settings);
        int active = 2;
        using AutoUpdateService service = Service(checker, settings, updater, () => Volatile.Read(ref active));

        // Busy: the command is not killed for the update, and looking again changes nothing.
        Assert.Equal(AutoUpdateOutcome.Deferred, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(AutoUpdateOutcome.Deferred, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(0, updater.Calls);

        // Idle: the update starts.
        Volatile.Write(ref active, 0);
        Assert.Equal(AutoUpdateOutcome.Started, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(1, updater.Calls);
    }

    [Fact]
    public async Task A_failed_installation_is_not_repeated_before_the_back_off_has_passed()
    {
        var updater = new RecordingAgentUpdater { Result = ExecutionResult.Failure("internal", "The checksum does not match.") };
        var settings = new FakeUpdateSettings { AutoInstall = true };
        var clock = new UpdateClock();
        using UpdateChecker checker = KnownRelease(settings);
        using AutoUpdateService service = Service(checker, settings, updater, () => 0, time: clock);

        Assert.Equal(AutoUpdateOutcome.Failed, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(AutoUpdateOutcome.BackedOff, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(1, updater.Calls);

        clock.Now += TimeSpan.FromHours(1);
        Assert.Equal(AutoUpdateOutcome.Failed, await service.TryInstallAsync(CancellationToken.None));
        Assert.Equal(2, updater.Calls);
    }

    [Fact]
    public async Task An_exception_of_the_updater_is_a_failure_and_never_escapes()
    {
        var updater = new RecordingAgentUpdater { Failure = new InvalidOperationException("boom") };
        var settings = new FakeUpdateSettings { AutoInstall = true };
        using UpdateChecker checker = KnownRelease(settings);
        using AutoUpdateService service = Service(checker, settings, updater, () => 0);

        Assert.Equal(AutoUpdateOutcome.Failed, await service.TryInstallAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_background_service_waits_for_an_idle_agent_and_then_installs_the_release_that_the_checker_publishes()
    {
        var updater = new RecordingAgentUpdater();
        var settings = new FakeUpdateSettings { AutoInstall = true };
        using UpdateChecker checker = UpdateSamples.Checker(new FakeReleaseSource(), settings, UpdateSamples.Options());
        int active = 1;
        using AutoUpdateService service = Service(checker, settings, updater, () => Volatile.Read(ref active));

        await service.StartAsync(CancellationToken.None);
        try
        {
            // The status change wakes the service; the command that is running keeps it from installing.
            checker.Apply(UpdateSamples.Release());
            await Task.Delay(250);
            Assert.Equal(0, updater.Calls);

            Volatile.Write(ref active, 0);
            await WaitUntilAsync(() => updater.Calls >= 1);

            // Installed once: the version is left alone afterwards.
            await Task.Delay(250);
            Assert.Equal(1, updater.Calls);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void The_checker_tells_its_listeners_when_a_newer_release_is_found_and_when_it_goes_away()
    {
        var settings = new FakeUpdateSettings();
        using UpdateChecker checker = UpdateSamples.Checker(new FakeReleaseSource(), settings, UpdateSamples.Options());
        int changes = 0;
        checker.Changed += (_, _) => Interlocked.Increment(ref changes);

        checker.Apply(UpdateSamples.Release());
        Assert.Equal(1, Volatile.Read(ref changes));
        Assert.True(UpdateAvailability.IsNewer(checker.Current));

        // The same release again is no change.
        checker.Apply(UpdateSamples.Release());
        Assert.Equal(1, Volatile.Read(ref changes));

        checker.Apply(null);
        Assert.Equal(2, Volatile.Read(ref changes));
        Assert.False(UpdateAvailability.IsNewer(checker.Current));
    }

    [Fact]
    public async Task The_setting_reaches_the_agent_and_an_idle_agent_installs_a_release_without_a_click()
    {
        var updater = new RecordingAgentUpdater();
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(new FakeReleaseSource());
            services.AddSingleton<IAgentUpdater>(updater);
        });
        Assert.False(host.Service<IUpdateSettingsSource>().AutoInstall);

        // Absent means off: the setting is opt-in, and old settings files keep working.
        using (HttpResponseMessage old = await host.PutAsync("/api/v1/settings", "{\"schemaVersion\":1,\"name\":\"PC\"}"))
        {
            Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        }

        Assert.False(host.Service<IUpdateSettingsSource>().AutoInstall);

        host.Service<UpdateChecker>().Apply(UpdateSamples.Release());
        await Task.Delay(250);
        Assert.Equal(0, updater.Calls);

        using HttpResponseMessage saved = await host.PutAsync(
            "/api/v1/settings",
            "{\"schemaVersion\":1,\"name\":\"PC\",\"updates\":{\"autoInstall\":true}}");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(host.Service<IUpdateSettingsSource>().AutoInstall);

        // No command runs in the test host, so the agent is idle and the release that is known is installed.
        await WaitUntilAsync(() => updater.Calls >= 1);
        using HttpResponseMessage read = await host.GetAsync("/api/v1/settings");
        Assert.Contains("\"autoInstall\":true", await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_install_endpoint_runs_the_updater_and_reports_the_outcome()
    {
        var updater = new RecordingAgentUpdater();
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(new FakeReleaseSource());
            services.AddSingleton<IAgentUpdater>(updater);
        });

        using HttpResponseMessage response = await host.PostAsync("/api/v1/updates/install");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        UpdateInstallResult result = JsonSerializer.Deserialize(
            await response.Content.ReadAsStringAsync(), ApiJsonContext.Default.UpdateInstallResult)!;
        Assert.True(result.Succeeded);
        Assert.Equal("Updating to 1.2.0; the agent restarts when the installer replaces its files.", result.Message);
        Assert.Equal(1, updater.Calls);
    }

    [Fact]
    public async Task The_install_endpoint_answers_a_refused_update_with_a_problem()
    {
        var updater = new RecordingAgentUpdater { Result = ExecutionResult.Failure("internal", "The checksum of the installer does not match.") };
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(new FakeReleaseSource());
            services.AddSingleton<IAgentUpdater>(updater);
        });

        using HttpResponseMessage response = await host.PostAsync("/api/v1/updates/install");

        System.Text.Json.Nodes.JsonNode problem = await ApiAssert.ProblemAsync(response, HttpStatusCode.Conflict, "update_refused");
        Assert.Equal("The checksum of the installer does not match.", problem["detail"]!.GetValue<string>());
        Assert.Equal(1, updater.Calls);
    }

    [Fact]
    public async Task The_install_endpoint_refuses_without_calling_the_updater_where_the_agent_cannot_update_itself()
    {
        var updater = new RecordingAgentUpdater();
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: false));
            services.AddSingleton<IAgentUpdater>(updater);
        });

        using HttpResponseMessage response = await host.PostAsync("/api/v1/updates/install");

        _ = await ApiAssert.ProblemAsync(response, HttpStatusCode.Conflict, "update_not_supported");
        Assert.Equal(0, updater.Calls);
    }

    [Fact]
    public async Task The_install_endpoint_needs_a_session()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IAgentUpdater>(new RecordingAgentUpdater());
        });

        using HttpResponseMessage response = await host.SendAsync(HttpMethod.Post, "/api/v1/updates/install", anonymous: true);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_tray_status_reports_a_newer_release_and_whether_it_can_be_installed()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(new FakeReleaseSource());
        });
        ITrayStatusSource source = host.Service<ITrayStatusSource>();

        TrayStatus before = await source.GetAsync(CancellationToken.None);
        Assert.False(before.UpdateAvailable);
        Assert.Null(before.LatestVersion);
        Assert.True(before.CanInstallUpdate);

        host.Service<UpdateChecker>().Apply(UpdateSamples.Release());
        TrayStatus after = await source.GetAsync(CancellationToken.None);
        Assert.True(after.UpdateAvailable);
        Assert.Equal(UpdateSamples.LatestVersion, after.LatestVersion);
        Assert.True(after.CanInstallUpdate);

        // The release of the installed version is no update.
        host.Service<UpdateChecker>().Apply(UpdateSamples.Release(UpdateSamples.InstalledVersion));
        TrayStatus current = await source.GetAsync(CancellationToken.None);
        Assert.False(current.UpdateAvailable);
        Assert.Null(current.LatestVersion);
    }

    [Fact]
    public async Task The_tray_status_offers_no_update_where_the_agent_cannot_install_it()
    {
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: false));
        });
        host.Service<UpdateChecker>().Apply(UpdateSamples.Release());

        TrayStatus status = await host.Service<ITrayStatusSource>().GetAsync(CancellationToken.None);

        Assert.False(status.UpdateAvailable);
        Assert.Null(status.LatestVersion);
        Assert.False(status.CanInstallUpdate);
    }

    [Fact]
    public async Task The_tray_actions_check_and_install_through_the_checker_and_the_updater()
    {
        var updater = new RecordingAgentUpdater();
        var releases = new FakeReleaseSource();
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(releases);
            services.AddSingleton<IAgentUpdater>(updater);
        });
        ITrayUpdateActions actions = host.Service<ITrayUpdateActions>();

        await actions.CheckForUpdatesAsync(CancellationToken.None);
        Assert.Equal(1, releases.LatestCalls);
        Assert.Equal(UpdateSamples.LatestVersion, host.Service<UpdateChecker>().Current.LatestVersion);
        Assert.Equal(0, updater.Calls);

        await actions.InstallUpdateAsync(CancellationToken.None);
        Assert.Equal(1, updater.Calls);
    }

    private static UpdateChecker KnownRelease(FakeUpdateSettings settings)
    {
        UpdateChecker checker = UpdateSamples.Checker(new FakeReleaseSource(), settings, UpdateSamples.Options());
        checker.Apply(UpdateSamples.Release());
        return checker;
    }

    private static AutoUpdateService Service(
        UpdateChecker checker,
        FakeUpdateSettings settings,
        IAgentUpdater updater,
        Func<int> activeRuns,
        UpdateOptions? options = null,
        TimeProvider? time = null)
    {
        return new AutoUpdateService(
            checker,
            settings,
            updater,
            activeRuns,
            options ?? UpdateSamples.Options(),
            time ?? TimeProvider.System,
            NullLogger<AutoUpdateService>.Instance);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected automatic update did not happen in time.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class RecordingAgentUpdater : IAgentUpdater
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ExecutionResult Result { get; set; } = new(0, "Updating to 1.2.0; the agent restarts when the installer replaces its files.", string.Empty);

        public Exception? Failure { get; set; }

        public Task<ExecutionResult> UpdateAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Failure is null ? Task.FromResult(Result) : Task.FromException<ExecutionResult>(Failure);
        }
    }
}
