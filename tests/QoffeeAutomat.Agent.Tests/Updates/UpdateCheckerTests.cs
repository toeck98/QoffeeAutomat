using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using QoffeeAutomat.Agent.Tests.Api;
using QoffeeAutomat.Agent.Updates;
using QoffeeAutomat.Contracts.Api;

namespace QoffeeAutomat.Agent.Tests.Updates;

/// <summary>
/// Periodic, startup and manual update checks (<see cref="UpdateChecker"/> and <c>/api/v1/updates</c>).
/// </summary>
[Trait("Category", "Updates")]
public sealed class UpdateCheckerTests
{
    [Fact]
    public async Task Startup_check_runs_when_check_and_check_on_start_are_enabled()
    {
        var releases = new FakeReleaseSource();
        var settings = new FakeUpdateSettings { CheckEnabled = true, CheckOnStart = true };
        using UpdateChecker checker = UpdateSamples.Checker(releases, settings, UpdateSamples.Options(initialDelay: TimeSpan.Zero));

        await checker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => releases.LatestCalls >= 1 && checker.Current.LatestVersion == UpdateSamples.LatestVersion);
            Assert.Equal(UpdateSamples.LatestVersion, checker.Current.LatestVersion);
        }
        finally
        {
            await checker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Startup_check_is_skipped_when_check_on_start_is_disabled()
    {
        var releases = new FakeReleaseSource();
        var settings = new FakeUpdateSettings { CheckEnabled = true, CheckOnStart = false, Interval = TimeSpan.FromHours(24) };
        var clock = new UpdateClock();
        using UpdateChecker checker = UpdateSamples.Checker(releases, settings, UpdateSamples.Options(initialDelay: TimeSpan.Zero), clock);

        await checker.StartAsync(CancellationToken.None);
        try
        {
            // Let several settings poll cycles pass without advancing the clock past the 24-hour interval.
            await Task.Delay(150);
            Assert.Equal(0, releases.LatestCalls);

            // Once the interval has elapsed, the periodic check runs.
            clock.Now += TimeSpan.FromHours(24);
            await WaitUntilAsync(() => releases.LatestCalls >= 1 && checker.Current.LatestVersion == UpdateSamples.LatestVersion);
            Assert.Equal(UpdateSamples.LatestVersion, checker.Current.LatestVersion);
        }
        finally
        {
            await checker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Manual_check_queries_github_even_when_automatic_checks_are_off()
    {
        var releases = new FakeReleaseSource();
        var settings = new FakeUpdateSettings { CheckEnabled = false, CheckOnStart = false };
        using UpdateChecker checker = UpdateSamples.Checker(releases, settings, UpdateSamples.Options());

        string? error = await checker.CheckManuallyAsync(CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(1, releases.LatestCalls);
        Assert.Equal(UpdateSamples.LatestVersion, checker.Current.LatestVersion);
    }

    [Fact]
    public async Task Manual_check_returns_the_error_message_when_github_fails()
    {
        var releases = new FakeReleaseSource { Failure = new HttpRequestException("Network unreachable") };
        var settings = new FakeUpdateSettings { CheckEnabled = false };
        using UpdateChecker checker = UpdateSamples.Checker(releases, settings, UpdateSamples.Options());

        string? error = await checker.CheckManuallyAsync(CancellationToken.None);

        Assert.Equal("Network unreachable", error);
        Assert.Null(checker.Current.LatestVersion);
    }

    [Fact]
    public async Task The_updates_endpoints_report_status_and_run_a_manual_check()
    {
        var releases = new FakeReleaseSource();
        await using ApiTestHost host = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(UpdateSamples.Options(supported: true, initialDelay: TimeSpan.FromHours(1)));
            services.AddSingleton<IReleaseSource>(releases);
        });

        using HttpResponseMessage before = await host.GetAsync("/api/v1/updates");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        UpdateStatusResponse initial = JsonSerializer.Deserialize(
            await before.Content.ReadAsStringAsync(), ApiJsonContext.Default.UpdateStatusResponse)!;
        Assert.True(initial.Supported);
        Assert.Equal(UpdateSamples.InstalledVersion, initial.InstalledVersion);
        Assert.Null(initial.LatestVersion);
        Assert.False(initial.UpdateAvailable);

        using HttpResponseMessage check = await host.PostAsync("/api/v1/updates/check");
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        UpdateStatusResponse after = JsonSerializer.Deserialize(
            await check.Content.ReadAsStringAsync(), ApiJsonContext.Default.UpdateStatusResponse)!;
        Assert.True(after.Supported);
        Assert.Equal(UpdateSamples.LatestVersion, after.LatestVersion);
        Assert.True(after.UpdateAvailable);
        Assert.NotNull(after.CheckedAt);
        Assert.Null(after.Error);
        Assert.Equal(1, releases.LatestCalls);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected update check did not happen in time.");
            }

            await Task.Delay(20);
        }
    }
}
