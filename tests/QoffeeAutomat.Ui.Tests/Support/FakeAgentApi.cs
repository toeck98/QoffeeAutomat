using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Api;

namespace QoffeeAutomat.Ui.Tests.Support;

/// <summary>
/// An agent for component tests: answers with data that a test sets, records the calls, and keeps count of the live
/// metric streams that are open, so that a test can assert that leaving a page closes its stream.
/// </summary>
internal sealed class FakeAgentApi : IAgentApi
{
    private readonly object _gate = new();
    private readonly List<Channel<MetricStreamUpdate>> _streams = [];
    private readonly Channel<RunStreamItem> _runStream = Channel.CreateUnbounded<RunStreamItem>();
    private int _getAppsCalls;

    public SetupState? Setup { get; set; }

    public AuthMeResponse? Me { get; set; }

    public ApiException? SetupFailure { get; set; }

    public ApiException? LoginFailure { get; set; }

    public ApiException? StatusFailure { get; set; }

    public AgentStatus Status { get; set; } = Samples.Status();

    public LinkClientList Clients { get; set; } = Samples.Clients();

    public MetricList Catalog { get; set; } = Samples.Catalog();

    public MetricHistoryResponse History { get; set; } = Samples.History();

    public RunList Runs { get; set; } = Samples.Runs();

    public EventList Events { get; set; } = Samples.Events();

    /// <summary>The commands that the agent has; the fake keeps them up to date when a test patches, creates or deletes.</summary>
    public List<CommandDocument> Commands { get; set; } = Samples.Commands();

    public ApiException? CommandsFailure { get; set; }

    public ApiException? PatchFailure { get; set; }

    public ApiException? CreateFailure { get; set; }

    public ApiException? DeleteFailure { get; set; }

    public ApiException? StartRunFailure { get; set; }

    /// <summary>When set, a patch waits until the test completes it; the switch is then seen while the save is under way.</summary>
    public TaskCompletionSource? PatchGate { get; set; }

    public int CommandsCalls { get; private set; }

    public ApiException? GetCommandFailure { get; set; }

    public ApiException? ReplaceFailure { get; set; }

    public ApiException? TestFailure { get; set; }

    public ApiException? ValidateFailure { get; set; }

    /// <summary>The script files that the agent has.</summary>
    public ScriptSummaryList Scripts { get; set; } = new([]);

    /// <summary>What the agent says about a draft; by default every draft is valid.</summary>
    public Func<CommandDocument, ValidationReport> ValidationHandler { get; set; } = _ => new ValidationReport(true, []);

    /// <summary>What the agent says when a draft is tested, as a failure to throw; <c>null</c> accepts the run.</summary>
    public Func<CommandDocument, IReadOnlyDictionary<string, JsonElement>, ApiException?>? TestHandler { get; set; }

    public List<CommandDocument> Validated { get; } = [];

    public List<CommandDocument> Replaced { get; } = [];

    public List<(CommandDocument Draft, IReadOnlyDictionary<string, JsonElement> Variables)> TestRequests { get; } = [];

    public List<(string Id, CommandPatch Patch)> Patches { get; } = [];

    public List<CommandDocument> Created { get; } = [];

    public List<string> Deleted { get; } = [];

    public List<(string CommandId, IReadOnlyDictionary<string, JsonElement> Variables)> RunRequests { get; } = [];

    public int RunStreamsOpened { get; private set; }

    public int RunStreamsActive { get; private set; }

    public string? LastStreamedRun { get; private set; }

    public List<SetupRequest> SetupRequests { get; } = [];

    public List<LoginRequest> LoginRequests { get; } = [];

    public int LogOutCalls { get; private set; }

    public int StatusCalls { get; private set; }

    public int MetricCalls { get; private set; }

    /// <summary>The number of times that a stream was asked for, including the ones that failed to open.</summary>
    public int StreamAttempts { get; private set; }

    /// <summary>The number of streams that are open now.</summary>
    public int StreamsActive { get; private set; }

    /// <summary>The number of streams that were closed (disposed or cancelled by the caller).</summary>
    public int StreamsClosed { get; private set; }

    /// <summary>How many of the next stream requests fail with a network error before the stream is open.</summary>
    public int FailNextStreams { get; set; }

    public IReadOnlyList<string> LastStreamIds { get; private set; } = [];

    /// <summary>Sends an update to every open stream.</summary>
    public void Push(MetricStreamUpdate update)
    {
        lock (_gate)
        {
            foreach (Channel<MetricStreamUpdate> stream in _streams)
            {
                stream.Writer.TryWrite(update);
            }
        }
    }

    /// <summary>Ends every open stream the way a restarting agent does.</summary>
    public void EndStreams()
    {
        lock (_gate)
        {
            foreach (Channel<MetricStreamUpdate> stream in _streams)
            {
                stream.Writer.TryComplete();
            }
        }
    }

    /// <summary>The custom sensors that the agent has; the fake keeps them up to date when a test creates, replaces or deletes.</summary>
    public List<SensorDocument> Sensors { get; set; } = [];

    public ApiException? SensorsFailure { get; set; }

    public ApiException? SensorCreateFailure { get; set; }

    public ApiException? SensorReplaceFailure { get; set; }

    public ApiException? SensorDeleteFailure { get; set; }

    public ApiException? SensorTestFailure { get; set; }

    /// <summary>What the agent says when a draft sensor is sampled; by default the sensor yields 42.</summary>
    public Func<SensorDocument, SensorTestResult> SensorTestHandler { get; set; } = _ => new SensorTestResult(true, Samples.Number(42), null, 12);

    public List<SensorDocument> CreatedSensors { get; } = [];

    public List<SensorDocument> ReplacedSensors { get; } = [];

    public List<string> DeletedSensors { get; } = [];

    public List<SensorDocument> TestedSensors { get; } = [];

    /// <summary>The values that the agent holds for state sensors, as text by sensor id; a sensor that is not here has no value.</summary>
    public Dictionary<string, string> SensorValues { get; } = new(StringComparer.Ordinal);

    /// <summary>Fails reading a state value.</summary>
    public ApiException? SensorValueReadFailure { get; set; }

    /// <summary>Fails setting a state value, for example with status 422 and a problem at <c>/value</c>.</summary>
    public ApiException? SensorValueSetFailure { get; set; }

    /// <summary>The values that were set, in order: the sensor id and the text as typed.</summary>
    public List<(string Id, string Value)> SetSensorValues { get; } = [];

    /// <summary>The mode groups that the agent has; the fake keeps them up to date when a test creates, replaces or deletes.</summary>
    public List<ModeGroupDocument> ModeGroups { get; set; } = [];

    /// <summary>The state of the groups by group id; a group that is not here is in its default mode.</summary>
    public Dictionary<string, ModeState> ModeStates { get; } = new(StringComparer.Ordinal);

    public ApiException? ModeGroupsFailure { get; set; }

    public ApiException? ModeCreateFailure { get; set; }

    public ApiException? ModeReplaceFailure { get; set; }

    public ApiException? ModeDeleteFailure { get; set; }

    /// <summary>Fails starting a switch, for example with status 409 and the code <c>busy</c>.</summary>
    public ApiException? ModeSwitchFailure { get; set; }

    /// <summary>Fails reading the state of one group.</summary>
    public ApiException? ModeStateFailure { get; set; }

    public List<ModeGroupDocument> CreatedModeGroups { get; } = [];

    public List<ModeGroupDocument> ReplacedModeGroups { get; } = [];

    public List<string> DeletedModeGroups { get; } = [];

    /// <summary>The switches that were started, in order: the group id and the mode.</summary>
    public List<(string Id, string Mode)> ModeSwitches { get; } = [];

    /// <summary>How often the state of a single group was read.</summary>
    public int ModeStateCalls { get; private set; }

    /// <summary>Ends the switch of a group that is running: the target becomes the current mode, or the state becomes unknown.</summary>
    /// <param name="groupId">The group id.</param>
    /// <param name="succeeded">False leaves the state unknown, as a failing step with <c>onError: stop</c> does.</param>
    public void FinishModeSwitch(string groupId, bool succeeded = true)
    {
        ModeState state = ModeStateOf(groupId);
        ModeStates[groupId] = new ModeState(groupId, succeeded ? state.Target : null, false, null, Samples.Now);
    }

    /// <summary>Changes the state of a group the way a switch from Home Assistant does.</summary>
    /// <param name="state">The new state.</param>
    public void SetModeState(ModeState state)
    {
        ModeStates[state.GroupId] = state;
    }

    private ModeState ModeStateOf(string groupId)
    {
        if (ModeStates.TryGetValue(groupId, out ModeState? state))
        {
            return state;
        }

        ModeGroupDocument? group = ModeGroups.Find(candidate => candidate.Id == groupId);
        return new ModeState(groupId, group?.DefaultMode);
    }

    /// <summary>The templates of the gallery; the listing is derived from them.</summary>
    public List<TemplateDetail> Templates { get; set; } = [];

    public ApiException? TemplatesFailure { get; set; }

    public ApiException? TemplateDetailFailure { get; set; }

    public ApiException? TemplateInstantiateFailure { get; set; }

    public List<string> InstantiatedTemplates { get; } = [];

    /// <summary>The named secrets that the agent has (names and users, never values).</summary>
    public List<SecretSummary> Secrets { get; set; } = [];

    public ApiException? SecretsFailure { get; set; }

    public ApiException? SecretWriteFailure { get; set; }

    public ApiException? SecretDeleteFailure { get; set; }

    /// <summary>The secrets that the UI wrote, in order: name and value.</summary>
    public List<(string Name, string Value)> WrittenSecrets { get; } = [];

    public List<string> DeletedSecrets { get; } = [];

    /// <summary>What <see cref="InstantiateTemplateAsync"/> answers; by default a new command or sensor with the id of the template.</summary>
    public Func<TemplateDetail, TemplateInstantiation> TemplateInstantiateHandler { get; set; } =
        template => new TemplateInstantiation(
            template.Summary.Kind,
            template.Summary.Id,
            [.. template.Scripts.Select(script => new TemplateCreatedItem(TemplateKinds.Script, script.Name)), new TemplateCreatedItem(template.Summary.Kind, template.Summary.Id)]);

    public ApiException? OverrideFailure { get; set; }

    /// <summary>When set, saving an override waits until the test completes it.</summary>
    public TaskCompletionSource? OverrideGate { get; set; }

    public List<(string Id, MetricOverride Override)> Overrides { get; } = [];

    public int SettingsCalls { get; private set; }

    public AgentSettingsDocument Settings { get; set; } = new(DocumentSchema.CurrentVersion, "Study PC", Revision: 3);

    public ApiException? SettingsFailure { get; set; }

    public ApiException? SettingsPutFailure { get; set; }

    public List<AgentSettingsDocument> SettingsPuts { get; } = [];

    public ApiException? PairingStartFailure { get; set; }

    public ApiException? PairingReadFailure { get; set; }

    public ApiException? RevokeFailure { get; set; }

    /// <summary>How long a code that the fake hands out is valid.</summary>
    public TimeSpan PairingLifetime { get; set; } = TimeSpan.FromMinutes(5);

    public string PairingCode { get; set; } = "123456";

    public string Fingerprint { get; set; } = "AB:CD:EF:01:23:45:67:89";

    /// <summary>The active pairing code; <c>null</c> when there is none.</summary>
    public PairingInfo? Pairing { get; set; }

    public int PairingStarts { get; private set; }

    public int PairingCancels { get; private set; }

    public int PairingReads { get; private set; }

    public int ClientCalls { get; private set; }

    public List<string> Revoked { get; } = [];

    /// <summary>A client pairs with the active code: the code is used up and the client is in the list.</summary>
    public void CompletePairing(string name = "Home Assistant (new)")
    {
        // The panel polls on another thread: when it sees that the code is gone, the client must be in the list already.
        Clients = new LinkClientList([.. Clients.Clients, new LinkClientInfo("new-client", name, "homeassistant", DateTimeOffset.UtcNow, null, 0)]);
        Pairing = null;
    }

    public DisplayTopologySnapshot CurrentDisplays { get; set; } = new(
        [
            new DisplayMonitorLive(@"\\?\DISPLAY#DEL0001#1", "Dell U2723QE", 1, 0x10AC, 0xA001, true, true, 0, 0, 2560, 1440, 144, 0, 100, true, null, [100, 125, 150, 175, 200], true),
            new DisplayMonitorLive(@"\\?\DISPLAY#SAM0002#2", "Samsung S24", 2, 0x4C2D, 0xB002, true, false, 2560, 0, 1920, 1080, 60, 0, 100, null, null, [100, 125, 150], false),
            new DisplayMonitorLive(@"\\?\DISPLAY#LGD0003#3", "LG OLED TV", 3, 0x1E6D, 0xC003, false, false, 0, 0, 3840, 2160, 60, 0, 150, false, null, [100, 150, 200, 250, 300], true),
        ],
        null,
        false,
        null,
        true);

    public List<DisplayProfileDocument> DisplayProfiles { get; } = [];

    public List<DisplayProfileDocument> SavedDisplayProfiles { get; } = [];

    public List<string> DeletedDisplayProfiles { get; } = [];

    public List<(string Id, int? ConfirmSeconds)> AppliedDisplayProfiles { get; } = [];

    public int DisplayConfirmCalls { get; private set; }

    public int DisplayRevertCalls { get; private set; }

    public ApiException? DisplayFailure { get; set; }

    /// <summary>Fails only applying a display profile; the page still loads.</summary>
    public ApiException? DisplayApplyFailure { get; set; }

    public Task<DisplayTopologySnapshot> GetCurrentDisplaysAsync(CancellationToken cancellationToken = default)
    {
        if (DisplayFailure is not null)
        {
            return Task.FromException<DisplayTopologySnapshot>(DisplayFailure);
        }

        return Task.FromResult(CurrentDisplays);
    }

    public Task<DisplayProfileList> GetDisplayProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (DisplayFailure is not null)
        {
            return Task.FromException<DisplayProfileList>(DisplayFailure);
        }

        return Task.FromResult(new DisplayProfileList(
            [.. DisplayProfiles.OrderBy(p => p.Id, StringComparer.Ordinal)],
            CurrentDisplays.ActiveProfileId,
            CurrentDisplays.PendingConfirmation,
            CurrentDisplays.RevertInSeconds));
    }

    public Task<DisplayProfileDocument> PutDisplayProfileAsync(DisplayProfileDocument profile, CancellationToken cancellationToken = default)
    {
        if (DisplayFailure is not null)
        {
            return Task.FromException<DisplayProfileDocument>(DisplayFailure);
        }

        DisplayProfileDocument saved = profile with { Revision = (profile.Revision ?? 0) + 1, UpdatedAt = DateTimeOffset.UtcNow };
        SavedDisplayProfiles.Add(saved);
        DisplayProfiles.RemoveAll(p => string.Equals(p.Id, saved.Id, StringComparison.Ordinal));
        DisplayProfiles.Add(saved);
        return Task.FromResult(saved);
    }

    public Task DeleteDisplayProfileAsync(string id, CancellationToken cancellationToken = default)
    {
        if (DisplayFailure is not null)
        {
            return Task.FromException(DisplayFailure);
        }

        DeletedDisplayProfiles.Add(id);
        DisplayProfiles.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    public Task<DisplayApplyResult> ApplyDisplayProfileAsync(string id, int? confirmSeconds = null, CancellationToken cancellationToken = default)
    {
        if ((DisplayFailure ?? DisplayApplyFailure) is { } failure)
        {
            return Task.FromException<DisplayApplyResult>(failure);
        }

        AppliedDisplayProfiles.Add((id, confirmSeconds));
        bool pending = confirmSeconds is > 0;
        CurrentDisplays = CurrentDisplays with { ActiveProfileId = id, PendingConfirmation = pending, RevertInSeconds = pending ? confirmSeconds : null };
        return Task.FromResult(new DisplayApplyResult(true, $"Applied '{id}'.", pending, pending ? confirmSeconds : null));
    }

    public Task<DisplayApplyResult> ConfirmDisplayChangeAsync(CancellationToken cancellationToken = default)
    {
        DisplayConfirmCalls++;
        CurrentDisplays = CurrentDisplays with { PendingConfirmation = false, RevertInSeconds = null };
        return Task.FromResult(new DisplayApplyResult(true, "Display settings kept.", false, null));
    }

    public Task<DisplayApplyResult> RevertDisplayChangeAsync(CancellationToken cancellationToken = default)
    {
        DisplayRevertCalls++;
        CurrentDisplays = CurrentDisplays with { ActiveProfileId = null, PendingConfirmation = false, RevertInSeconds = null };
        return Task.FromResult(new DisplayApplyResult(true, "Display settings reverted.", false, null));
    }

    /// <summary>What the PC says about G-Helper; not installed by default, like on most PCs.</summary>
    public GHelperStatus GHelper { get; set; } = new(true, true, false, false, false, false, new GHelperLiveCapability(false, false));

    public GHelperConfigSnapshot? GHelperConfig { get; set; }

    public List<GHelperProfileDocument> GHelperProfiles { get; } = [];

    public List<GHelperProfileDocument> SavedGHelperProfiles { get; } = [];

    public List<string> DeletedGHelperProfiles { get; } = [];

    public List<string> AppliedGHelperProfiles { get; } = [];

    public int GHelperStatusCalls { get; private set; }

    public ApiException? GHelperFailure { get; set; }

    /// <summary>Fails only applying a G-Helper profile; the page still loads.</summary>
    public ApiException? GHelperApplyFailure { get; set; }

    public Task<GHelperStatus> GetGHelperStatusAsync(CancellationToken cancellationToken = default)
    {
        GHelperStatusCalls++;
        return GHelperFailure is null ? Task.FromResult(GHelper) : Task.FromException<GHelperStatus>(GHelperFailure);
    }

    public Task<GHelperConfigSnapshot> GetGHelperConfigAsync(CancellationToken cancellationToken = default)
    {
        ApiException? failure = GHelperFailure
            ?? (GHelperConfig is null
                ? new ApiException(409, new ApiProblem("about:blank", "Conflict", 409, "The configuration cannot be read.", "ghelper_config_unavailable"))
                : null);
        return failure is null ? Task.FromResult(GHelperConfig!) : Task.FromException<GHelperConfigSnapshot>(failure);
    }

    public Task<GHelperProfileList> GetGHelperProfilesAsync(CancellationToken cancellationToken = default)
    {
        return GHelperFailure is null
            ? Task.FromResult(new GHelperProfileList([.. GHelperProfiles.OrderBy(p => p.Id, StringComparer.Ordinal)], GHelper.ActiveProfileId))
            : Task.FromException<GHelperProfileList>(GHelperFailure);
    }

    public Task<GHelperProfileDocument> PutGHelperProfileAsync(GHelperProfileDocument profile, CancellationToken cancellationToken = default)
    {
        if (GHelperFailure is not null)
        {
            return Task.FromException<GHelperProfileDocument>(GHelperFailure);
        }

        GHelperProfileDocument saved = profile with { Revision = (profile.Revision ?? 0) + 1, UpdatedAt = DateTimeOffset.UtcNow };
        SavedGHelperProfiles.Add(saved);
        GHelperProfiles.RemoveAll(p => string.Equals(p.Id, saved.Id, StringComparison.Ordinal));
        GHelperProfiles.Add(saved);
        return Task.FromResult(saved);
    }

    public Task DeleteGHelperProfileAsync(string id, CancellationToken cancellationToken = default)
    {
        if (GHelperFailure is not null)
        {
            return Task.FromException(GHelperFailure);
        }

        DeletedGHelperProfiles.Add(id);
        GHelperProfiles.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    public Task<GHelperApplyResult> ApplyGHelperProfileAsync(string id, CancellationToken cancellationToken = default)
    {
        if ((GHelperFailure ?? GHelperApplyFailure) is { } failure)
        {
            return Task.FromException<GHelperApplyResult>(failure);
        }

        AppliedGHelperProfiles.Add(id);
        GHelper = GHelper with { ActiveProfileId = id };
        return Task.FromResult(new GHelperApplyResult(true, $"Applied '{id}'.", GHelperApplyModes.Restart));
    }

    public Task<SetupState?> GetSetupStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(Setup);

    public Task<AuthMeResponse> SetUpAsync(SetupRequest request, CancellationToken cancellationToken = default)
    {
        SetupRequests.Add(request);
        if (SetupFailure is not null)
        {
            return Task.FromException<AuthMeResponse>(SetupFailure);
        }

        var me = new AuthMeResponse(true, "administrator", PasswordSet: true);
        Me = me;
        Setup = null;
        return Task.FromResult(me);
    }

    public Task<AuthMeResponse> LogInAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        LoginRequests.Add(request);
        if (LoginFailure is not null)
        {
            return Task.FromException<AuthMeResponse>(LoginFailure);
        }

        var me = new AuthMeResponse(true, "administrator", PasswordSet: true);
        Me = me;
        return Task.FromResult(me);
    }

    public Task LogOutAsync(CancellationToken cancellationToken = default)
    {
        LogOutCalls++;
        Me = null;
        return Task.CompletedTask;
    }

    public Task<AuthMeResponse?> GetMeAsync(CancellationToken cancellationToken = default) => Task.FromResult(Me);

    public Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        StatusCalls++;
        return StatusFailure is null ? Task.FromResult(Status) : Task.FromException<AgentStatus>(StatusFailure);
    }

    /// <summary>What <see cref="GetHubConfigAsync"/> returns: an agent that no hub manages.</summary>
    public HubConfigState HubConfig { get; set; } = new(
        false,
        0,
        null,
        new HubConfigPolicy("allow", "allow"),
        false,
        false,
        [],
        [],
        []);

    /// <summary>When set, <see cref="GetHubConfigAsync"/> fails with it, as an agent of an older version without the endpoint does.</summary>
    public ApiException? HubConfigFailure { get; set; }

    public Task<HubConfigState> GetHubConfigAsync(CancellationToken cancellationToken = default)
    {
        return HubConfigFailure is null ? Task.FromResult(HubConfig) : Task.FromException<HubConfigState>(HubConfigFailure);
    }

    /// <summary>What <see cref="GetHotkeyStatusAsync"/> returns.</summary>
    public HotkeyStatusResponse HotkeyStatus { get; set; } = new(true, []);

    public Task<HotkeyStatusResponse> GetHotkeyStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(HotkeyStatus);

    /// <summary>What <see cref="GetHardwareSensorStatusAsync"/> returns.</summary>
    public HardwareSensorStatus HardwareSensors { get; set; } = new(true, false, HardwareSensorStates.Off, "PawnIO", null, 0);

    /// <summary>What <see cref="GetUpdateStatusAsync"/> returns.</summary>
    public UpdateStatusResponse UpdateStatus { get; set; } = new(true, "1.0.0");

    /// <summary>What <see cref="CheckForUpdatesAsync"/> returns; falls back to <see cref="UpdateStatus"/> when null.</summary>
    public Func<UpdateStatusResponse>? OnCheckForUpdates { get; set; }

    /// <summary>How many times <see cref="CheckForUpdatesAsync"/> was called.</summary>
    public int UpdateCheckCalls { get; private set; }

    public Task<HardwareSensorStatus> GetHardwareSensorStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(HardwareSensors);

    public Task<UpdateStatusResponse> GetUpdateStatusAsync(CancellationToken cancellationToken = default) => Task.FromResult(UpdateStatus);

    public Task<UpdateStatusResponse> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        UpdateCheckCalls++;
        UpdateStatus = OnCheckForUpdates?.Invoke() ?? UpdateStatus;
        return Task.FromResult(UpdateStatus);
    }

    /// <summary>What <see cref="InstallUpdateAsync"/> returns; it throws <see cref="InstallUpdateFailure"/> instead when that is set.</summary>
    public UpdateInstallResult InstallUpdateResult { get; set; } = new(true, "Updating to 2.0.0; the agent restarts when the installer replaces its files.");

    /// <summary>Makes <see cref="InstallUpdateAsync"/> fail like an agent that refused the update.</summary>
    public ApiException? InstallUpdateFailure { get; set; }

    /// <summary>How many times <see cref="InstallUpdateAsync"/> was called.</summary>
    public int InstallUpdateCalls { get; private set; }

    public Task<UpdateInstallResult> InstallUpdateAsync(CancellationToken cancellationToken = default)
    {
        InstallUpdateCalls++;
        return InstallUpdateFailure is null ? Task.FromResult(InstallUpdateResult) : Task.FromException<UpdateInstallResult>(InstallUpdateFailure);
    }

    public Task<LinkClientList> GetLinkClientsAsync(CancellationToken cancellationToken = default)
    {
        ClientCalls++;
        return Task.FromResult(Clients);
    }

    public async Task<MetricOverridesDocument> PutMetricOverrideAsync(string id, MetricOverride change, CancellationToken cancellationToken = default)
    {
        Overrides.Add((id, change));
        if (OverrideGate is not null)
        {
            await OverrideGate.Task.WaitAsync(cancellationToken);
        }

        if (OverrideFailure is not null)
        {
            throw OverrideFailure;
        }

        List<MetricInfo> metrics = [.. Catalog.Metrics];
        int index = metrics.FindIndex(metric => metric.Id == id);
        if (index < 0)
        {
            throw new ApiException(404, Samples.Problem(404, "unknown_metric", "There is no metric with this id."));
        }

        MetricInfo current = metrics[index];
        metrics[index] = current with
        {
            Enabled = change.Enabled ?? current.Enabled,
            ExposeToHa = change.ExposeToHa ?? current.ExposeToHa,
            IntervalSeconds = change.IntervalSeconds ?? current.IntervalSeconds,
            Deadband = change.Deadband ?? current.Deadband,
        };
        Catalog = new MetricList(metrics);
        return new MetricOverridesDocument(DocumentSchema.CurrentVersion, new Dictionary<string, MetricOverride> { [id] = change }, Revision: Overrides.Count);
    }

    public Task<SensorList> GetSensorsAsync(CancellationToken cancellationToken = default)
    {
        return SensorsFailure is null
            ? Task.FromResult(new SensorList([.. Sensors]))
            : Task.FromException<SensorList>(SensorsFailure);
    }

    public Task<SensorDocument> CreateSensorAsync(SensorDocument sensor, CancellationToken cancellationToken = default)
    {
        CreatedSensors.Add(sensor);
        if (SensorCreateFailure is not null)
        {
            return Task.FromException<SensorDocument>(SensorCreateFailure);
        }

        if (Sensors.Exists(existing => existing.Id == sensor.Id))
        {
            return Task.FromException<SensorDocument>(new ApiException(409, Samples.Problem(409, "already_exists", "A sensor with this id exists.")));
        }

        SensorDocument stored = sensor with { Revision = 1 };
        Sensors.Add(stored);
        Sensors.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        return Task.FromResult(stored);
    }

    public Task<SensorDocument> ReplaceSensorAsync(SensorDocument sensor, CancellationToken cancellationToken = default)
    {
        ReplacedSensors.Add(sensor);
        if (SensorReplaceFailure is not null)
        {
            return Task.FromException<SensorDocument>(SensorReplaceFailure);
        }

        int index = Sensors.FindIndex(candidate => candidate.Id == sensor.Id);
        if (index < 0)
        {
            return Task.FromException<SensorDocument>(new ApiException(404, Samples.Problem(404, "unknown_sensor", "There is no sensor with this id.")));
        }

        if (sensor.Revision is { } expected && expected != Sensors[index].Revision)
        {
            return Task.FromException<SensorDocument>(new ApiException(412, Samples.Problem(412, "revision_mismatch", "The sensor was changed meanwhile.")));
        }

        SensorDocument stored = sensor with { Revision = (Sensors[index].Revision ?? 0) + 1 };
        Sensors[index] = stored;
        return Task.FromResult(stored);
    }

    public Task DeleteSensorAsync(string id, CancellationToken cancellationToken = default)
    {
        DeletedSensors.Add(id);
        if (SensorDeleteFailure is not null)
        {
            return Task.FromException(SensorDeleteFailure);
        }

        Sensors.RemoveAll(sensor => sensor.Id == id);
        return Task.CompletedTask;
    }

    public Task<SensorTestResult> TestSensorAsync(SensorDocument draft, CancellationToken cancellationToken = default)
    {
        TestedSensors.Add(draft);
        return SensorTestFailure is null
            ? Task.FromResult(SensorTestHandler(draft))
            : Task.FromException<SensorTestResult>(SensorTestFailure);
    }

    public Task<SensorValue> GetSensorValueAsync(string id, CancellationToken cancellationToken = default)
    {
        if (SensorValueReadFailure is not null)
        {
            return Task.FromException<SensorValue>(SensorValueReadFailure);
        }

        SensorDocument? sensor = Sensors.Find(candidate => candidate.Id == id);
        if (sensor is null)
        {
            return Task.FromException<SensorValue>(new ApiException(404, Samples.Problem(404, "unknown_sensor", "There is no sensor with this id.")));
        }

        return Task.FromResult(new SensorValue(id, SensorValues.TryGetValue(id, out string? text) ? Samples.Text(text) : null, null));
    }

    public Task<SensorValue> SetSensorValueAsync(string id, string value, CancellationToken cancellationToken = default)
    {
        SetSensorValues.Add((id, value));
        if (SensorValueSetFailure is not null)
        {
            return Task.FromException<SensorValue>(SensorValueSetFailure);
        }

        SensorValues[id] = value;
        return Task.FromResult(new SensorValue(id, Samples.Text(value), Samples.Now));
    }

    public List<AppDocument> Apps { get; } = [];

    public Dictionary<string, bool> AppRunningStates { get; } = new(StringComparer.Ordinal);

    public List<(string Id, bool Running)> AppControls { get; } = [];

    public List<AppDocument> SavedApps { get; } = [];

    public List<string> DeletedApps { get; } = [];

    public ApiException? AppsFailure { get; set; }

    public ApiException? AppSaveFailure { get; set; }

    public ApiException? AppControlFailure { get; set; }

    /// <summary>
    /// True: an accepted start or stop shows in <see cref="AppRunningStates"/> at once. False: the request is only accepted
    /// (as the agent does with 202), and the test sets the state itself when the process is supposed to have started or stopped.
    /// </summary>
    public bool AppControlAppliesImmediately { get; set; } = true;

    /// <summary>How often the apps were read.</summary>
    public int GetAppsCalls => Volatile.Read(ref _getAppsCalls);

    public Task<AppList> GetAppsAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _getAppsCalls);
        if (AppsFailure is not null)
        {
            return Task.FromException<AppList>(AppsFailure);
        }

        IReadOnlyList<AppItem> items =
        [
            .. Apps
                .OrderBy(app => app.Id, StringComparer.Ordinal)
                .Select(app => new AppItem(app, new AppState(app.Id, AppRunningStates.GetValueOrDefault(app.Id), app.GetEffectiveProcessName()))),
        ];
        return Task.FromResult(new AppList(items));
    }

    public List<string> RunningProcesses { get; } = [];

    public int RunningProcessRequests { get; private set; }

    public Task<RunningProcessList> GetRunningProcessesAsync(CancellationToken cancellationToken = default)
    {
        RunningProcessRequests++;
        return Task.FromResult(new RunningProcessList([.. RunningProcesses]));
    }

    public Task<AppItem> GetAppAsync(string id, CancellationToken cancellationToken = default)
    {
        AppDocument? app = Apps.Find(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        return app is null
            ? Task.FromException<AppItem>(new ApiException(404, Samples.Problem(404, "unknown_app", "There is no managed application with this id.")))
            : Task.FromResult(new AppItem(app, new AppState(app.Id, AppRunningStates.GetValueOrDefault(app.Id), app.GetEffectiveProcessName())));
    }

    public Task<AppDocument> PutAppAsync(AppDocument app, CancellationToken cancellationToken = default)
    {
        SavedApps.Add(app);
        if (AppSaveFailure is not null)
        {
            return Task.FromException<AppDocument>(AppSaveFailure);
        }

        int index = Apps.FindIndex(existing => string.Equals(existing.Id, app.Id, StringComparison.Ordinal));
        int nextRev = index >= 0 ? (Apps[index].Revision ?? 0) + 1 : 1;
        AppDocument saved = app with { SchemaVersion = DocumentSchema.CurrentVersion, Revision = nextRev, UpdatedAt = Samples.Now, Origin = DocumentOrigins.Local };
        if (index >= 0)
        {
            Apps[index] = saved;
        }
        else
        {
            Apps.Add(saved);
        }

        return Task.FromResult(saved);
    }

    public Task DeleteAppAsync(string id, CancellationToken cancellationToken = default)
    {
        DeletedApps.Add(id);
        Apps.RemoveAll(app => string.Equals(app.Id, id, StringComparison.Ordinal));
        AppRunningStates.Remove(id);
        return Task.CompletedTask;
    }

    public Task<AppControlStarted> ControlAppAsync(string id, bool running, CancellationToken cancellationToken = default)
    {
        AppControls.Add((id, running));
        if (AppControlFailure is not null)
        {
            return Task.FromException<AppControlStarted>(AppControlFailure);
        }

        if (AppControlAppliesImmediately)
        {
            AppRunningStates[id] = running;
        }

        return Task.FromResult(new AppControlStarted("run-" + AppControls.Count, id, running));
    }

    public Task<ModeGroupList> GetModeGroupsAsync(CancellationToken cancellationToken = default)
    {
        if (ModeGroupsFailure is not null)
        {
            return Task.FromException<ModeGroupList>(ModeGroupsFailure);
        }

        IReadOnlyList<ModeGroupItem> items =
        [
            .. ModeGroups
                .OrderBy(group => group.Id, StringComparer.Ordinal)
                .Select(group => new ModeGroupItem(group, ModeStateOf(group.Id))),
        ];
        return Task.FromResult(new ModeGroupList(items));
    }

    public Task<ModeGroupDocument> CreateModeGroupAsync(ModeGroupDocument group, CancellationToken cancellationToken = default)
    {
        CreatedModeGroups.Add(group);
        if (ModeCreateFailure is not null)
        {
            return Task.FromException<ModeGroupDocument>(ModeCreateFailure);
        }

        if (ModeGroups.Exists(existing => existing.Id == group.Id))
        {
            return Task.FromException<ModeGroupDocument>(new ApiException(409, Samples.Problem(409, "already_exists", "A mode group with this id exists.")));
        }

        ModeGroupDocument stored = group with { Revision = 1 };
        ModeGroups.Add(stored);
        return Task.FromResult(stored);
    }

    public Task<ModeGroupDocument> ReplaceModeGroupAsync(ModeGroupDocument group, CancellationToken cancellationToken = default)
    {
        ReplacedModeGroups.Add(group);
        if (ModeReplaceFailure is not null)
        {
            return Task.FromException<ModeGroupDocument>(ModeReplaceFailure);
        }

        int index = ModeGroups.FindIndex(candidate => candidate.Id == group.Id);
        if (index < 0)
        {
            return Task.FromException<ModeGroupDocument>(new ApiException(404, Samples.Problem(404, "unknown_mode_group", "There is no mode group with this id.")));
        }

        if (group.Revision is { } expected && expected != ModeGroups[index].Revision)
        {
            return Task.FromException<ModeGroupDocument>(new ApiException(412, Samples.Problem(412, "revision_mismatch", "The mode group was changed meanwhile.")));
        }

        ModeGroupDocument stored = group with { Revision = (ModeGroups[index].Revision ?? 0) + 1 };
        ModeGroups[index] = stored;
        return Task.FromResult(stored);
    }

    public Task DeleteModeGroupAsync(string id, CancellationToken cancellationToken = default)
    {
        DeletedModeGroups.Add(id);
        if (ModeDeleteFailure is not null)
        {
            return Task.FromException(ModeDeleteFailure);
        }

        ModeGroups.RemoveAll(group => group.Id == id);
        ModeStates.Remove(id);
        return Task.CompletedTask;
    }

    public Task<ModeState> GetModeStateAsync(string id, CancellationToken cancellationToken = default)
    {
        ModeStateCalls++;
        if (ModeStateFailure is not null)
        {
            return Task.FromException<ModeState>(ModeStateFailure);
        }

        return ModeGroups.Exists(group => group.Id == id)
            ? Task.FromResult(ModeStateOf(id))
            : Task.FromException<ModeState>(new ApiException(404, Samples.Problem(404, "unknown_mode_group", "There is no mode group with this id.")));
    }

    public Task<ModeSwitchStarted> SwitchModeAsync(string id, string mode, CancellationToken cancellationToken = default)
    {
        ModeSwitches.Add((id, mode));
        if (ModeSwitchFailure is not null)
        {
            return Task.FromException<ModeSwitchStarted>(ModeSwitchFailure);
        }

        ModeGroupDocument? group = ModeGroups.Find(candidate => candidate.Id == id);
        if (group is null)
        {
            return Task.FromException<ModeSwitchStarted>(new ApiException(404, Samples.Problem(404, "unknown_mode_group", "There is no mode group with this id.")));
        }

        if (!group.Modes.Any(candidate => candidate.Id == mode))
        {
            return Task.FromException<ModeSwitchStarted>(new ApiException(422, Samples.Problem(422, "unknown_mode", "The group has no such mode.")));
        }

        ModeState state = ModeStateOf(id);
        if (state.Switching)
        {
            return Task.FromException<ModeSwitchStarted>(new ApiException(409, Samples.Problem(409, "busy", "A switch of this group is running.")));
        }

        ModeStates[id] = state with { Switching = true, Target = mode };
        return Task.FromResult(new ModeSwitchStarted("run-" + ModeSwitches.Count.ToString(CultureInfo.InvariantCulture), id, mode));
    }

    public Task<TemplateList> GetTemplatesAsync(CancellationToken cancellationToken = default)
    {
        return TemplatesFailure is null
            ? Task.FromResult(new TemplateList([.. Templates.Select(template => template.Summary)]))
            : Task.FromException<TemplateList>(TemplatesFailure);
    }

    public Task<TemplateDetail> GetTemplateAsync(string id, CancellationToken cancellationToken = default)
    {
        if (TemplateDetailFailure is not null)
        {
            return Task.FromException<TemplateDetail>(TemplateDetailFailure);
        }

        TemplateDetail? found = Templates.Find(template => template.Summary.Id == id);
        return found is null
            ? Task.FromException<TemplateDetail>(new ApiException(404, Samples.Problem(404, "unknown_template", "There is no template with this id.")))
            : Task.FromResult(found);
    }

    public Task<TemplateInstantiation> InstantiateTemplateAsync(string id, CancellationToken cancellationToken = default)
    {
        InstantiatedTemplates.Add(id);
        if (TemplateInstantiateFailure is not null)
        {
            return Task.FromException<TemplateInstantiation>(TemplateInstantiateFailure);
        }

        TemplateDetail? found = Templates.Find(template => template.Summary.Id == id);
        return found is null
            ? Task.FromException<TemplateInstantiation>(new ApiException(404, Samples.Problem(404, "unknown_template", "There is no template with this id.")))
            : Task.FromResult(TemplateInstantiateHandler(found));
    }

    public Task<SecretList> GetSecretsAsync(CancellationToken cancellationToken = default)
    {
        return SecretsFailure is null
            ? Task.FromResult(new SecretList([.. Secrets.OrderBy(secret => secret.Name, StringComparer.Ordinal)]))
            : Task.FromException<SecretList>(SecretsFailure);
    }

    public Task<SecretSummary> PutSecretAsync(string name, string value, CancellationToken cancellationToken = default)
    {
        WrittenSecrets.Add((name, value));
        if (SecretWriteFailure is not null)
        {
            return Task.FromException<SecretSummary>(SecretWriteFailure);
        }

        SecretSummary? existing = Secrets.Find(secret => secret.Name == name);
        SecretSummary stored = existing ?? new SecretSummary(name);
        if (existing is null)
        {
            Secrets.Add(stored);
        }

        return Task.FromResult(stored);
    }

    public Task DeleteSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        DeletedSecrets.Add(name);
        if (SecretDeleteFailure is not null)
        {
            return Task.FromException(SecretDeleteFailure);
        }

        Secrets.RemoveAll(secret => secret.Name == name);
        return Task.CompletedTask;
    }

    public Task<PairingInfo> StartPairingAsync(CancellationToken cancellationToken = default)
    {
        PairingStarts++;
        if (PairingStartFailure is not null)
        {
            return Task.FromException<PairingInfo>(PairingStartFailure);
        }

        PairingInfo info = new(PairingCode, DateTimeOffset.UtcNow + PairingLifetime, Fingerprint);
        Pairing = info;
        return Task.FromResult(info);
    }

    public Task<PairingInfo?> GetPairingAsync(CancellationToken cancellationToken = default)
    {
        PairingReads++;
        if (PairingReadFailure is not null)
        {
            return Task.FromException<PairingInfo?>(PairingReadFailure);
        }

        // The agent answers 204 for a code that expired.
        PairingInfo? active = Pairing is { } info && info.ExpiresAt > DateTimeOffset.UtcNow ? info : null;
        return Task.FromResult(active);
    }

    public Task CancelPairingAsync(CancellationToken cancellationToken = default)
    {
        PairingCancels++;
        Pairing = null;
        return Task.CompletedTask;
    }

    public Task RevokeLinkClientAsync(string id, CancellationToken cancellationToken = default)
    {
        Revoked.Add(id);
        if (RevokeFailure is not null)
        {
            return Task.FromException(RevokeFailure);
        }

        if (!Clients.Clients.Any(client => client.Id == id))
        {
            return Task.FromException(new ApiException(404, Samples.Problem(404, "unknown_client", "There is no paired client with this id.")));
        }

        Clients = new LinkClientList([.. Clients.Clients.Where(client => client.Id != id)]);
        return Task.CompletedTask;
    }

    public Task<AgentSettingsDocument> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        SettingsCalls++;
        return SettingsFailure is null ? Task.FromResult(Settings) : Task.FromException<AgentSettingsDocument>(SettingsFailure);
    }

    public Task<AgentSettingsDocument> PutSettingsAsync(AgentSettingsDocument settings, CancellationToken cancellationToken = default)
    {
        SettingsPuts.Add(settings);
        if (SettingsPutFailure is not null)
        {
            return Task.FromException<AgentSettingsDocument>(SettingsPutFailure);
        }

        if (settings.Revision is { } expected && expected != Settings.Revision)
        {
            return Task.FromException<AgentSettingsDocument>(new ApiException(412, Samples.Problem(412, "revision_mismatch", "The settings were changed meanwhile.")));
        }

        Settings = settings with { Revision = (Settings.Revision ?? 0) + 1 };
        return Task.FromResult(Settings);
    }

    public List<ChangePasswordRequest> PasswordChanges { get; } = [];

    public ApiException? PasswordFailure { get; set; }

    public Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        PasswordChanges.Add(request);
        return PasswordFailure is null ? Task.CompletedTask : Task.FromException(PasswordFailure);
    }

    public int Restarts { get; private set; }

    public ApiException? RestartFailure { get; set; }

    public Task RestartAgentAsync(CancellationToken cancellationToken = default)
    {
        Restarts++;
        return RestartFailure is null ? Task.CompletedTask : Task.FromException(RestartFailure);
    }

    /// <summary>The queries of <see cref="QueryRunsAsync"/>, in order.</summary>
    public List<RunQuery> RunQueries { get; } = [];

    public ApiException? RunsFailure { get; set; }

    /// <summary>The details that <see cref="GetRunAsync"/> answers with, by run id.</summary>
    public Dictionary<string, RunDetail> RunDetails { get; } = new(StringComparer.Ordinal) { ["r1"] = Samples.RunDetail("r1"), ["r2"] = Samples.RunDetail("r2") };

    public Task<RunList> QueryRunsAsync(RunQuery query, CancellationToken cancellationToken = default)
    {
        RunQueries.Add(query);
        if (RunsFailure is not null)
        {
            return Task.FromException<RunList>(RunsFailure);
        }

        IEnumerable<RunSummary> runs = Runs.Runs;
        if (!string.IsNullOrEmpty(query.Command))
        {
            runs = runs.Where(run => run.Command == query.Command);
        }

        if (!string.IsNullOrEmpty(query.Source))
        {
            runs = runs.Where(run => run.Source == query.Source);
        }

        if (query.FailedOnly)
        {
            runs = runs.Where(run => !run.Succeeded);
        }

        RunSummary[] all = [.. runs];
        RunSummary[] page = [.. all.Skip(query.Offset).Take(query.Limit)];
        return Task.FromResult(new RunList(page, query.Limit, query.Offset, query.Offset + page.Length < all.Length));
    }

    public Task<RunDetail> GetRunAsync(string id, CancellationToken cancellationToken = default)
    {
        return RunDetails.TryGetValue(id, out RunDetail? detail)
            ? Task.FromResult(detail)
            : Task.FromException<RunDetail>(new ApiException(404, Samples.Problem(404, "not_found", "There is no run with this id.")));
    }

    public List<(int Limit, string? Type)> EventQueries { get; } = [];

    public Task<EventList> QueryEventsAsync(int limit, string? type, CancellationToken cancellationToken = default)
    {
        EventQueries.Add((limit, type));
        IEnumerable<EventInfo> events = Events.Events;
        if (!string.IsNullOrEmpty(type))
        {
            events = events.Where(item => item.Type == type);
        }

        return Task.FromResult(new EventList([.. events.Take(limit)]));
    }

    /// <summary>The log of the agent, oldest first; <see cref="GetLogsAsync"/> filters it by level.</summary>
    public List<LogEntry> LogEntries { get; set; } = Samples.Logs();

    public List<(string Level, int Limit)> LogQueries { get; } = [];

    public ApiException? LogsFailure { get; set; }

    public Task<LogList> GetLogsAsync(string level, int limit, CancellationToken cancellationToken = default)
    {
        LogQueries.Add((level, limit));
        if (LogsFailure is not null)
        {
            return Task.FromException<LogList>(LogsFailure);
        }

        int minimum = Samples.LogRank(level);
        LogEntry[] matching = [.. LogEntries.Where(entry => Samples.LogRank(entry.Level) >= minimum)];
        return Task.FromResult(new LogList([.. matching.Skip(Math.Max(0, matching.Length - limit))]));
    }

    public DownloadedFile ExportFile { get; set; } = new("qoffeeautomat-config-20260101-120000.zip", "application/zip", [1, 2, 3]);

    public DownloadedFile DiagnosticsFile { get; set; } = new("qoffeeautomat-diagnostics-20260101-120000.zip", "application/zip", [4, 5, 6]);

    public ApiException? ExportFailure { get; set; }

    public int Exports { get; private set; }

    public int DiagnosticsDownloads { get; private set; }

    public Task<DownloadedFile> ExportConfigAsync(CancellationToken cancellationToken = default)
    {
        Exports++;
        return ExportFailure is null ? Task.FromResult(ExportFile) : Task.FromException<DownloadedFile>(ExportFailure);
    }

    public Task<DownloadedFile> DownloadDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        DiagnosticsDownloads++;
        return ExportFailure is null ? Task.FromResult(DiagnosticsFile) : Task.FromException<DownloadedFile>(ExportFailure);
    }

    /// <summary>What <see cref="PreviewImportAsync"/> answers with.</summary>
    public ConfigImportPreview Preview { get; set; } = Samples.ImportPreview();

    public ApiException? PreviewFailure { get; set; }

    public List<(byte[] Archive, bool IncludeSettings)> Previews { get; } = [];

    public ConfigImportResult ImportResult { get; set; } = new(1, 1, 0, false, false);

    public ApiException? ImportFailure { get; set; }

    public List<(byte[] Archive, bool IncludeSettings)> Imports { get; } = [];

    public Task<ConfigImportPreview> PreviewImportAsync(byte[] archive, bool includeSettings, CancellationToken cancellationToken = default)
    {
        Previews.Add((archive, includeSettings));
        return PreviewFailure is null ? Task.FromResult(Preview) : Task.FromException<ConfigImportPreview>(PreviewFailure);
    }

    public Task<ConfigImportResult> ImportConfigAsync(byte[] archive, bool includeSettings, CancellationToken cancellationToken = default)
    {
        Imports.Add((archive, includeSettings));
        return ImportFailure is null ? Task.FromResult(ImportResult) : Task.FromException<ConfigImportResult>(ImportFailure);
    }

    /// <summary>The revisions that <see cref="GetRevisionsAsync"/> answers with, by kind and id.</summary>
    public Dictionary<(string Kind, string Id), RevisionList> Revisions { get; } = new()
    {
        [(RevisionKinds.Command, "lock_screen")] = Samples.RevisionsOf(RevisionKinds.Command, "lock_screen", 3),
        [(RevisionKinds.Settings, "settings")] = Samples.RevisionsOf(RevisionKinds.Settings, "settings", 3),
    };

    public ApiException? RevisionsFailure { get; set; }

    public ApiException? RestoreFailure { get; set; }

    public List<(string Kind, string Id, int Revision, int? Expected)> Restores { get; } = [];

    public Task<RevisionList> GetRevisionsAsync(string kind, string id, CancellationToken cancellationToken = default)
    {
        if (RevisionsFailure is not null)
        {
            return Task.FromException<RevisionList>(RevisionsFailure);
        }

        return Revisions.TryGetValue((kind, id), out RevisionList? list)
            ? Task.FromResult(list)
            : Task.FromException<RevisionList>(new ApiException(404, Samples.Problem(404, "not_found", "There is no such document.")));
    }

    public Task RestoreRevisionAsync(string kind, string id, int revision, int? expectedRevision, CancellationToken cancellationToken = default)
    {
        Restores.Add((kind, id, revision, expectedRevision));
        if (RestoreFailure is not null)
        {
            return Task.FromException(RestoreFailure);
        }

        if (Revisions.TryGetValue((kind, id), out RevisionList? list) && list.Current is { } current)
        {
            // The restored revision is stored as a new one.
            int next = current + 1;
            Revisions[(kind, id)] = list with { Current = next, Revisions = [new RevisionEntry(next, Samples.Now), .. list.Revisions] };
        }

        return Task.CompletedTask;
    }

    public Task<MetricList> GetMetricsAsync(CancellationToken cancellationToken = default)
    {
        MetricCalls++;
        return Task.FromResult(Catalog);
    }

    public Task<MetricHistoryResponse> GetMetricHistoryAsync(IReadOnlyList<string> metricIds, int seconds, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(History);
    }

    public Task<RunList> GetRunsAsync(int limit, CancellationToken cancellationToken = default) => Task.FromResult(Runs);

    public Task<EventList> GetEventsAsync(int limit, CancellationToken cancellationToken = default) => Task.FromResult(Events);

    public Task<CommandList> GetCommandsAsync(CancellationToken cancellationToken = default)
    {
        CommandsCalls++;
        return CommandsFailure is null
            ? Task.FromResult(new CommandList([.. Commands]))
            : Task.FromException<CommandList>(CommandsFailure);
    }

    public async Task<CommandDocument> PatchCommandAsync(string id, CommandPatch patch, CancellationToken cancellationToken = default)
    {
        Patches.Add((id, patch));
        if (PatchGate is not null)
        {
            await PatchGate.Task.WaitAsync(cancellationToken);
        }

        if (PatchFailure is not null)
        {
            throw PatchFailure;
        }

        int index = Commands.FindIndex(command => command.Id == id);
        if (index < 0)
        {
            throw new ApiException(404, Samples.Problem(404, "unknown_command", "There is no command with this id."));
        }

        CommandDocument changed = Commands[index] with
        {
            Enabled = patch.Enabled ?? Commands[index].Enabled,
            ExposeToHa = patch.ExposeToHa ?? Commands[index].ExposeToHa,
            Revision = (Commands[index].Revision ?? 0) + 1,
        };
        Commands[index] = changed;
        return changed;
    }

    public Task<CommandDocument> CreateCommandAsync(CommandDocument command, CancellationToken cancellationToken = default)
    {
        Created.Add(command);
        if (CreateFailure is not null)
        {
            return Task.FromException<CommandDocument>(CreateFailure);
        }

        if (Commands.Exists(existing => existing.Id == command.Id))
        {
            return Task.FromException<CommandDocument>(new ApiException(409, Samples.Problem(409, "already_exists", "A command with this id exists.")));
        }

        CommandDocument stored = command with { Revision = 1 };
        Commands.Add(stored);
        Commands.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        return Task.FromResult(stored);
    }

    public Task<CommandDocument> GetCommandAsync(string id, CancellationToken cancellationToken = default)
    {
        if (GetCommandFailure is not null)
        {
            return Task.FromException<CommandDocument>(GetCommandFailure);
        }

        CommandDocument? command = Commands.Find(candidate => candidate.Id == id);
        return command is null
            ? Task.FromException<CommandDocument>(new ApiException(404, Samples.Problem(404, "unknown_command", "There is no command with this id.")))
            : Task.FromResult(command);
    }

    public Task<CommandDocument> ReplaceCommandAsync(CommandDocument command, CancellationToken cancellationToken = default)
    {
        Replaced.Add(command);
        if (ReplaceFailure is not null)
        {
            return Task.FromException<CommandDocument>(ReplaceFailure);
        }

        int index = Commands.FindIndex(candidate => candidate.Id == command.Id);
        if (index < 0)
        {
            return Task.FromException<CommandDocument>(new ApiException(404, Samples.Problem(404, "unknown_command", "There is no command with this id.")));
        }

        if (command.Revision is { } expected && expected != Commands[index].Revision)
        {
            return Task.FromException<CommandDocument>(new ApiException(412, Samples.Problem(412, "revision_mismatch", "The command was changed meanwhile.")));
        }

        CommandDocument stored = command with { Revision = (Commands[index].Revision ?? 0) + 1 };
        Commands[index] = stored;
        return Task.FromResult(stored);
    }

    public Task<ValidationReport> ValidateCommandAsync(CommandDocument draft, CancellationToken cancellationToken = default)
    {
        Validated.Add(draft);
        return ValidateFailure is null
            ? Task.FromResult(ValidationHandler(draft))
            : Task.FromException<ValidationReport>(ValidateFailure);
    }

    public Task<RunStarted> TestCommandAsync(CommandDocument draft, IReadOnlyDictionary<string, JsonElement> variables, CancellationToken cancellationToken = default)
    {
        TestRequests.Add((draft, variables));
        ApiException? failure = TestFailure ?? TestHandler?.Invoke(draft, variables);
        if (failure is not null)
        {
            return Task.FromException<RunStarted>(failure);
        }

        return Task.FromResult(new RunStarted("test-" + TestRequests.Count.ToString(CultureInfo.InvariantCulture), draft.Id, "test"));
    }

    public Task<ScriptSummaryList> GetScriptsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Scripts);

    public Task DeleteCommandAsync(string id, CancellationToken cancellationToken = default)
    {
        Deleted.Add(id);
        if (DeleteFailure is not null)
        {
            return Task.FromException(DeleteFailure);
        }

        Commands.RemoveAll(command => command.Id == id);
        return Task.CompletedTask;
    }

    public Task<RunStarted> StartRunAsync(string commandId, IReadOnlyDictionary<string, JsonElement> variables, CancellationToken cancellationToken = default)
    {
        RunRequests.Add((commandId, variables));
        if (StartRunFailure is not null)
        {
            return Task.FromException<RunStarted>(StartRunFailure);
        }

        return Task.FromResult(new RunStarted("run-" + RunRequests.Count.ToString(CultureInfo.InvariantCulture), commandId, "ui"));
    }

    /// <summary>Sends an item to the output stream of the run; the end item ends the stream.</summary>
    public void PushRun(RunStreamItem item) => _runStream.Writer.TryWrite(item);

    /// <summary>Ends the output stream of the run without an end item, the way a lost connection does.</summary>
    public void EndRunStream() => _runStream.Writer.TryComplete();

    public async IAsyncEnumerable<RunStreamItem> StreamRunAsync(string runId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        RunStreamsOpened++;
        RunStreamsActive++;
        LastStreamedRun = runId;
        try
        {
            await foreach (RunStreamItem item in _runStream.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
                if (item.End is not null)
                {
                    yield break;
                }
            }
        }
        finally
        {
            RunStreamsActive--;
        }
    }

    public async IAsyncEnumerable<MetricStreamUpdate> StreamMetricsAsync(
        IReadOnlyList<string> metricIds,
        int intervalSeconds,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Channel<MetricStreamUpdate> channel = Channel.CreateUnbounded<MetricStreamUpdate>();
        lock (_gate)
        {
            StreamAttempts++;
            if (FailNextStreams > 0)
            {
                FailNextStreams--;
                throw new ApiException(0, Samples.Problem(0, ApiException.NetworkErrorCode, "The agent cannot be reached."));
            }

            _streams.Add(channel);
            StreamsActive++;
            LastStreamIds = [.. metricIds];
        }

        try
        {
            await foreach (MetricStreamUpdate update in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return update;
            }
        }
        finally
        {
            lock (_gate)
            {
                _streams.Remove(channel);

                // Tests wait without the lock until no stream is active and then read the number of closed ones.
                StreamsClosed++;
                StreamsActive--;
            }
        }
    }
}
