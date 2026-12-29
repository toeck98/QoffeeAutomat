using System.Text.Json;
using Microsoft.Extensions.Logging;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Config;
using QoffeeAutomat.Core.GHelper;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Platform.Windows.Sessions;

namespace QoffeeAutomat.Platform.Windows.Tests.Sessions;

/// <summary>
/// The G-Helper requests between the agent and the SessionHost (PLAN.md S11, D-058, T728) over a real pipe: what was found reaches the agent, the
/// changes reach the SessionHost, an elevated G-Helper is ended by the service, and the firmware is changed without the SessionHost.
/// </summary>
[Trait("Category", "SessionIpc")]
public sealed class GHelperRequestTests : IDisposable
{
    private const string Exe = @"C:\Tools\GHelper\GHelper.exe";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "qa-ghelper-ipc-" + Guid.NewGuid().ToString("N"));
    private readonly ConfigStore _config;
    private readonly SessionHarness _harness = new();
    private readonly FakeGHelper _ghelper = new();
    private readonly FakeFirmware _firmware = new();
    private readonly FakeTerminator _terminator = new();
    private readonly WindowsGHelperProvider _provider;

    public GHelperRequestTests()
    {
        _config = new ConfigStore(
            new ConfigStoreOptions
            {
                ConfigDirectory = Path.Combine(_directory, "config"),
                ScriptsDirectory = Path.Combine(_directory, "scripts"),
                EnableWatcher = false,
            },
            TimeProvider.System);
        _provider = new WindowsGHelperProvider(_harness.Bridge, _config, _firmware, _terminator, logger: _harness.Logger);
    }

    public void Dispose()
    {
        _harness.Dispose();
        _config.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task Without_a_session_nothing_is_available()
    {
        GHelperSnapshot snapshot = await _provider.QueryAsync(CancellationToken.None);
        Assert.False(snapshot.Available);
        Assert.False(snapshot.Installed);

        ExecutionResult result = await _provider.ApplyConfigAsync(Members("""{ "charge_limit": 80 }"""), CancellationToken.None);
        Assert.Equal(ErrorCodes.NoSession, result.ErrorCode);
    }

    [Fact]
    public async Task What_the_session_helper_found_reaches_the_agent()
    {
        await ConnectAsync();
        _firmware.Status = 0x00010000;

        GHelperSnapshot snapshot = await _provider.QueryAsync(CancellationToken.None);

        Assert.True(snapshot is { Available: true, Installed: true, ManualPath: false, ProcessId: 42 });
        Assert.Equal(Exe, snapshot.ExePath);
        Assert.Equal(100, snapshot.Config!["charge_limit"].GetInt32());
        Assert.True(snapshot.Live is { PerformanceMode: true, ChargeLimit: true });
        Assert.Null(_ghelper.ExePath);
    }

    [Fact]
    public async Task The_paths_of_the_settings_and_the_changes_reach_the_session_helper()
    {
        SaveResult<AgentSettingsDocument> saved = await _config.Local.SaveAsync(
            new AgentSettingsDocument(DocumentSchema.CurrentVersion, "PC") { GHelper = new GHelperPathSettings(Exe) },
            expectedRevision: null,
            CancellationToken.None);
        Assert.True(saved.IsApplied);
        await ConnectAsync();

        ExecutionResult result = await _provider.ApplyConfigAsync(Members("""{ "charge_limit": 80, "old": null }"""), CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal(Exe, _ghelper.ExePath);
        IReadOnlyDictionary<string, JsonElement> changes = Assert.Single(_ghelper.Applied);
        Assert.Equal(80, changes["charge_limit"].GetInt32());
        Assert.Equal(JsonValueKind.Null, changes["old"].ValueKind);
        Assert.True((await _provider.QueryAsync(CancellationToken.None)).ManualPath);
        Assert.Empty(_terminator.Asked);
    }

    [Fact]
    public async Task An_elevated_G_Helper_is_ended_by_the_service_and_the_request_is_repeated()
    {
        await ConnectAsync();
        _ghelper.Outcomes.Enqueue(new GHelperWriteOutcome(false, "It runs elevated.", ErrorCodes.ElevationUnavailable, [42]));
        _terminator.Path = Exe;

        ExecutionResult result = await _provider.ApplyConfigAsync(Members("""{ "charge_limit": 80 }"""), CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal([(42, SessionHarness.SessionId)], _terminator.Asked);
        Assert.Equal(2, _ghelper.Applied.Count);
        Assert.Equal(Exe, _ghelper.ExePath);
    }

    [Fact]
    public async Task A_process_that_is_not_G_Helper_is_not_ended_and_the_request_fails()
    {
        await ConnectAsync();
        _ghelper.Outcomes.Enqueue(new GHelperWriteOutcome(false, "It runs elevated.", ErrorCodes.ElevationUnavailable, [42]));

        ExecutionResult result = await _provider.ApplyConfigAsync(Members("""{ "charge_limit": 80 }"""), CancellationToken.None);

        Assert.Equal(ErrorCodes.ElevationUnavailable, result.ErrorCode);
        Assert.Equal("It runs elevated.", result.StandardError);
        Assert.Single(_ghelper.Applied);
    }

    [Fact]
    public async Task An_exception_in_the_session_helper_is_answered_with_its_reason()
    {
        await ConnectAsync();
        _ghelper.Failure = new InvalidOperationException("Broken.");

        ExecutionResult result = await _provider.ApplyConfigAsync(Members("""{ "charge_limit": 80 }"""), CancellationToken.None);

        Assert.Equal(ErrorCodes.Internal, result.ErrorCode);
        Assert.Contains("InvalidOperationException: Broken.", result.StandardError, StringComparison.Ordinal);
        Assert.Contains(_harness.Logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Broken.", StringComparison.Ordinal));

        // The connection survives.
        _ghelper.Failure = null;
        Assert.True((await _provider.QueryAsync(CancellationToken.None)).Installed);
    }

    [Fact]
    public async Task Live_changes_go_to_the_firmware_without_the_session_helper()
    {
        _firmware.Status = 0x00010000;

        ExecutionResult result = await _provider.ApplyLiveAsync(2, 80, CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal([2u, 80u], _firmware.Written);
        Assert.Empty(_ghelper.Applied);

        _firmware.Status = null;
        Assert.False((await _provider.ApplyLiveAsync(2, null, CancellationToken.None)).Succeeded);
    }

    [Fact]
    public void The_terminator_only_ends_G_Helper()
    {
        // This test process is no GHelper.exe, and its session is right.
        using var self = System.Diagnostics.Process.GetCurrentProcess();

        Assert.Null(new GHelperTerminator().Terminate(self.Id, self.SessionId));
    }

    private static Dictionary<string, JsonElement> Members(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(member => member.Name, member => member.Value.Clone(), StringComparer.Ordinal);
    }

    private async Task ConnectAsync()
    {
        await _harness.StartAsync();
        _harness.StartHost(ghelper: _ghelper);
        await _harness.NextSessionReadyAsync();
    }

    private sealed class FakeGHelper : IGHelperService
    {
        public Exception? Failure { get; set; }

        public string? ExePath { get; private set; }

        public List<IReadOnlyDictionary<string, JsonElement>> Applied { get; } = [];

        public Queue<GHelperWriteOutcome> Outcomes { get; } = new();

        public GHelperReading Query(string? exePath, string? configPath)
        {
            ExePath = exePath;
            return Failure is null
                ? new GHelperReading(true, 42, GHelperSources.Process, Exe, @"C:\Tools\GHelper\config.json", Members("""{ "charge_limit": 100 }"""))
                : throw Failure;
        }

        public GHelperWriteOutcome Apply(IReadOnlyDictionary<string, JsonElement> changes, string? exePath, string? configPath)
        {
            ExePath = exePath;
            if (Failure is not null)
            {
                throw Failure;
            }

            Applied.Add(changes);
            return Outcomes.TryDequeue(out GHelperWriteOutcome? outcome) ? outcome : new GHelperWriteOutcome(true, "Restarted.");
        }
    }

    private sealed class FakeFirmware : IAsusFirmware
    {
        public uint? Status { get; set; }

        public List<uint> Written { get; } = [];

        public uint? GetStatus(uint deviceId) => Status;

        public bool SetStatus(uint deviceId, uint value)
        {
            Written.Add(value);
            return true;
        }
    }

    private sealed class FakeTerminator : IGHelperTerminator
    {
        public string? Path { get; set; }

        public List<(int ProcessId, int SessionId)> Asked { get; } = [];

        public string? Terminate(int processId, int sessionId)
        {
            Asked.Add((processId, sessionId));
            return Path;
        }
    }
}
