using System.Diagnostics;
using Microsoft.Extensions.Logging;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Windows.Sessions;
using QoffeeAutomat.SessionHost.Actions;

namespace QoffeeAutomat.Platform.Windows.Tests.Sessions;

/// <summary>
/// The display requests between the agent and the SessionHost (PLAN.md S11, D-054, T727): a failure of the display code reaches the agent
/// at once with its reason, the connection survives it, and the agent logs what was asked and what came back.
/// </summary>
[Trait("Category", "SessionIpc")]
public sealed class DisplayRequestTests
{
    private static readonly DisplayMonitorConfig Samsung = new(
        @"\\?\DISPLAY#SAM721B#5&210cbdce&0&UID8448#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
        "SAMSUNG",
        8448,
        11596,
        29211,
        true,
        true,
        0,
        0,
        3840,
        2160,
        120);

    [Fact]
    public async Task A_display_service_that_throws_is_answered_with_the_reason_instead_of_a_timeout()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        var displays = new FakeDisplays { Failure = new ArgumentOutOfRangeException("monitors", "Index was outside the bounds of the array.") };
        using RunningHost host = harness.StartHost(displays: displays);
        await harness.NextSessionReadyAsync();
        var provider = new WindowsDisplayConfigProvider(harness.Bridge, applyTimeout: TimeSpan.FromMinutes(1), logger: harness.Logger);

        var clock = Stopwatch.StartNew();
        ExecutionResult result = await provider.ApplyAsync([Samsung], validateOnly: false, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ErrorCodes.Internal, result.ErrorCode);
        Assert.Contains("ArgumentOutOfRangeException", result.StandardError, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The answer must not wait for the timeout.");

        // The connection survives: the next request is answered as well.
        displays.Failure = null;
        ExecutionResult second = await provider.ApplyAsync([Samsung], validateOnly: true, CancellationToken.None);
        Assert.True(second.Succeeded);
        Assert.Equal(2, displays.Calls);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("could not apply it (internal)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_configuration_that_windows_refuses_reaches_the_agent_with_its_code_and_win32_error_and_is_logged()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        const string Refusal = "Windows does not accept this display configuration: Falscher Parameter (Win32 error 87, ERROR_INVALID_PARAMETER).";
        var displays = new FakeDisplays { Outcome = new DisplayApplyOutcome(false, Refusal, ErrorCodes.InvalidVars) };
        using RunningHost host = harness.StartHost(displays: displays);
        await harness.NextSessionReadyAsync();
        var provider = new WindowsDisplayConfigProvider(harness.Bridge, logger: harness.Logger);

        ExecutionResult result = await provider.ApplyAsync([Samsung], validateOnly: false, CancellationToken.None);

        Assert.Equal(ErrorCodes.InvalidVars, result.ErrorCode);
        Assert.Equal(Refusal, result.StandardError);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Level == LogLevel.Information && entry.Message.Contains("to apply 1 monitor(s) (1 enabled)", StringComparison.Ordinal));
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Win32 error 87", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_query_that_throws_reads_as_unsupported_and_carries_the_reason()
    {
        using var harness = new SessionHarness();
        await harness.StartAsync();
        var displays = new FakeDisplays { Failure = new ArgumentException("Bad topology.") };
        using RunningHost host = harness.StartHost(displays: displays);
        await harness.NextSessionReadyAsync();
        var provider = new WindowsDisplayConfigProvider(harness.Bridge, logger: harness.Logger);

        DisplayTopologySnapshot snapshot = await provider.QueryAsync(CancellationToken.None);

        Assert.False(snapshot.Supported);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Bad topology.", StringComparison.Ordinal));
    }

    private sealed class FakeDisplays : IDisplayConfigService
    {
        private int _calls;

        public Exception? Failure { get; set; }

        public DisplayApplyOutcome Outcome { get; set; } = new(true, "The display configuration is valid.");

        public int Calls => Volatile.Read(ref _calls);

        public DisplayQueryOutcome Query()
        {
            Interlocked.Increment(ref _calls);
            return Failure is null ? new DisplayQueryOutcome(true, []) : throw Failure;
        }

        public DisplayApplyOutcome Apply(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly)
        {
            Interlocked.Increment(ref _calls);
            return Failure is null ? Outcome : throw Failure;
        }
    }
}
