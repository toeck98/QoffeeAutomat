using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Manifest;
using QoffeeAutomat.Core.Metrics;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Commands;

/// <summary>The audio actions that the media player commands run, and their parameters (the actions themselves belong to the platform, S11).</summary>
internal static class MediaAudioActions
{
    /// <summary>The name of <c>audio.set_volume</c>.</summary>
    public const string SetVolume = "audio.set_volume";

    /// <summary>The name of its parameter.</summary>
    public const string LevelParameter = "Level";

    /// <summary>The name of <c>audio.set_mute</c>.</summary>
    public const string SetMute = "audio.set_mute";

    /// <summary>The name of its parameter.</summary>
    public const string MutedParameter = "Muted";
}

/// <summary>
/// Commands that the agent provides itself and that exist whatever the configuration says (PLAN.md S06, T705). They are not
/// documents in the config store: the <see cref="CommandRegistry"/> finds them by id, the manifest announces them, and
/// the <see cref="CommandEngine"/> executes them without an action handler. They cannot be edited, disabled or deleted, and
/// their ids are reserved (a stored command cannot use them).
/// </summary>
public static class SystemCommands
{
    /// <summary>The id of the maintenance mode switch.</summary>
    public const string MaintenanceId = "agent_maintenance";

    /// <summary>The name of its boolean variable: true switches the maintenance mode on (the agent is paused).</summary>
    public const string MaintenanceVariable = "Enabled";

    /// <summary>
    /// The maintenance mode switch: a command with one boolean variable and a Home Assistant <c>switch</c> control whose
    /// state is the metric <see cref="AgentMetricIds.Paused"/>. It is the only command that runs while the agent is paused,
    /// otherwise nobody could switch the maintenance mode off again.
    /// </summary>
    public static CommandDocument Maintenance { get; } = new(
        DocumentSchema.CommandVersion,
        MaintenanceId,
        "Maintenance mode",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.System,
        new BuiltinAction("agent.maintenance"),
        Description: "While the maintenance mode is on, the agent rejects every command with the error paused.",
        Icon: "mdi:wrench",
        Parameters:
        [
            new ParameterDefinition(
                MaintenanceVariable,
                ParameterTypes.Flag,
                Required: true,
                Description: "True switches the maintenance mode on, false switches it off."),
        ],
        HaControl: new HaControl(HaControlTypes.Switch, MaintenanceVariable, AgentMetricIds.Paused),
        TimeoutSeconds: 10,
        Concurrency: ConcurrencyModes.Exclusive,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>The id of the command that shows a notification on the desktop (T702).</summary>
    public const string NotifyId = "agent_notify";

    /// <summary>The id of the command that controls the current media session (T716).</summary>
    public const string MediaControlId = "agent_media_control";

    /// <summary>The id of the command that sets the master volume for the media player of Home Assistant (T716).</summary>
    public const string MediaVolumeId = "agent_media_volume";

    /// <summary>The id of the command that mutes or unmutes the sound for the media player of Home Assistant (T716).</summary>
    public const string MediaMuteId = "agent_media_mute";

    /// <summary>
    /// Shows a toast notification (<c>notify.toast</c>, T702, D-044). It has no Home Assistant control: the notify entity and the
    /// action <c>qoffeeautomat.send_notification</c> of the integration run it by id. The manifest announces it only together with
    /// the feature <see cref="AgentFeatures.Notify"/>.
    /// </summary>
    public static CommandDocument Notify { get; } = new(
        DocumentSchema.CommandVersion,
        NotifyId,
        "Show notification",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(NotifyToastSpec.ActionName),
        Description: "Shows a notification on the desktop of the logged-in user, with up to three buttons that raise the event notification_action.",
        Icon: "mdi:message-badge",
        Parameters: NotifyToastSpec.Parameters,
        HaControl: null,
        TimeoutSeconds: 30,
        Concurrency: ConcurrencyModes.Parallel,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>
    /// Controls the current media session (<c>media.control</c>, T716, D-038): the Home Assistant media player runs it for play,
    /// pause, next, previous and stop. Announced only together with the feature <see cref="AgentFeatures.Media"/>.
    /// </summary>
    public static CommandDocument MediaControl { get; } = new(
        DocumentSchema.CommandVersion,
        MediaControlId,
        "Control media playback",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(MediaControlSpec.ActionName),
        Description: "Sends play, pause, next, previous or stop to the current media session of the logged-in user.",
        Icon: "mdi:play-pause",
        Parameters: MediaControlSpec.Parameters,
        HaControl: null,
        TimeoutSeconds: 10,
        Concurrency: ConcurrencyModes.Queue,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>The id of the command that keeps the computer awake (T715, T719).</summary>
    public const string KeepAwakeId = "agent_keep_awake";

    /// <summary>The id of the command that switches the default audio playback device (T713, T719).</summary>
    public const string AudioOutputDeviceId = "agent_audio_output_device";

    /// <summary>The id of the command that switches the default audio recording device (T713, T719).</summary>
    public const string AudioInputDeviceId = "agent_audio_input_device";

    /// <summary>The master volume for the media player (<c>audio.set_volume</c>) and a Home Assistant <c>number</c> slider; announced together with the feature <see cref="AgentFeatures.Media"/>.</summary>
    public static CommandDocument MediaVolume { get; } = new(
        DocumentSchema.CommandVersion,
        MediaVolumeId,
        "Set volume",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(MediaAudioActions.SetVolume),
        Description: "Sets the master volume of the default playback device, in percent.",
        Icon: "mdi:volume-high",
        Parameters:
        [
            new ParameterDefinition(
                MediaAudioActions.LevelParameter,
                ParameterTypes.WholeNumber,
                Required: true,
                Min: 0,
                Max: 100,
                Step: 1,
                Unit: "%",
                Description: "The master volume of the default playback device."),
        ],
        HaControl: new HaControl(HaControlTypes.Number, MediaAudioActions.LevelParameter, SessionMetricIds.Volume),
        TimeoutSeconds: 10,
        Concurrency: ConcurrencyModes.Restart,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>
    /// The mute switch for the media player (<c>audio.set_mute</c>) and a Home Assistant <c>switch</c>; announced together with the feature
    /// <see cref="AgentFeatures.Media"/>. Its name is "Mute" (D-055): the switch is on while the sound is muted, so the name says what "on"
    /// means. Only the name changed; the id <see cref="MediaMuteId"/>, and with it the unique id and the entity id in Home Assistant, stays.
    /// </summary>
    public static CommandDocument MediaMute { get; } = new(
        DocumentSchema.CommandVersion,
        MediaMuteId,
        "Mute",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(MediaAudioActions.SetMute),
        Description: "Mutes or unmutes the default playback device.",
        Icon: "mdi:volume-off",
        Parameters:
        [
            new ParameterDefinition(
                MediaAudioActions.MutedParameter,
                ParameterTypes.Flag,
                Required: true,
                Description: "True mutes, false unmutes."),
        ],
        HaControl: new HaControl(HaControlTypes.Switch, MediaAudioActions.MutedParameter, SessionMetricIds.Muted),
        TimeoutSeconds: 10,
        Concurrency: ConcurrencyModes.Restart,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>
    /// The keep-awake switch (<c>power.keep_awake</c>, T715, T719): a Home Assistant <c>switch</c> on <c>On</c> whose state is the real
    /// metric <see cref="PowerActionSpec.KeepAwakeMetric"/>. Announced only when the platform provides <c>power.keep_awake</c>.
    /// </summary>
    public static CommandDocument KeepAwake { get; } = new(
        DocumentSchema.CommandVersion,
        KeepAwakeId,
        "Keep awake",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.System,
        new BuiltinAction(PowerActionSpec.KeepAwake),
        Description: "Keeps the computer from going to sleep while the switch is on. The request ends with the agent and is not restored after a restart.",
        Icon: "mdi:coffee",
        Parameters: PowerActionSpec.KeepAwakeParameters,
        HaControl: new HaControl(HaControlTypes.Switch, PowerActionSpec.On, PowerActionSpec.KeepAwakeMetric),
        TimeoutSeconds: 30,
        Concurrency: ConcurrencyModes.Exclusive,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>
    /// The audio output device selector (<c>audio.set_default_output</c>, T713, T719): a Home Assistant <c>select</c> whose options come
    /// from and whose state is <see cref="SessionMetricIds.AudioOutputDevice"/>. Announced only when the platform provides
    /// <c>audio.set_default_output</c>.
    /// </summary>
    public static CommandDocument AudioOutputDevice { get; } = new(
        DocumentSchema.CommandVersion,
        AudioOutputDeviceId,
        "Audio output device",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(AudioDeviceSpec.SetDefaultOutput),
        Description: "Switches the default audio playback device. The options are the active playback devices.",
        Icon: "mdi:speaker",
        Parameters:
        [
            new ParameterDefinition(
                AudioDeviceSpec.Device,
                ParameterTypes.Choice,
                Required: true,
                OptionsFrom: SessionMetricIds.AudioOutputDevice,
                Description: "The playback device that becomes the default."),
        ],
        HaControl: new HaControl(HaControlTypes.Select, AudioDeviceSpec.Device, SessionMetricIds.AudioOutputDevice),
        TimeoutSeconds: 30,
        Concurrency: ConcurrencyModes.Exclusive,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>
    /// The audio input device selector (<c>audio.set_default_input</c>, T713, T719): a Home Assistant <c>select</c> whose options come
    /// from and whose state is <see cref="SessionMetricIds.AudioInputDevice"/>. Announced only when the platform provides
    /// <c>audio.set_default_input</c>.
    /// </summary>
    public static CommandDocument AudioInputDevice { get; } = new(
        DocumentSchema.CommandVersion,
        AudioInputDeviceId,
        "Audio input device",
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.User,
        new BuiltinAction(AudioDeviceSpec.SetDefaultInput),
        Description: "Switches the default audio recording device. The options are the active recording devices.",
        Icon: "mdi:microphone-settings",
        Parameters:
        [
            new ParameterDefinition(
                AudioDeviceSpec.Device,
                ParameterTypes.Choice,
                Required: true,
                OptionsFrom: SessionMetricIds.AudioInputDevice,
                Description: "The recording device that becomes the default."),
        ],
        HaControl: new HaControl(HaControlTypes.Select, AudioDeviceSpec.Device, SessionMetricIds.AudioInputDevice),
        TimeoutSeconds: 30,
        Concurrency: ConcurrencyModes.Exclusive,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>The id of the command that updates the agent (T704).</summary>
    public const string AgentUpdateId = "agent_update";

    /// <summary>
    /// Updates the agent from the newest release (<c>agent.update</c>, T704, D-046): the Home Assistant update entity runs it for
    /// <c>update.install</c>. It runs as the system, because the installer needs administrator rights, and it is announced only
    /// together with the feature <see cref="AgentFeatures.Update"/>. Its timeout covers the download; the installer is started
    /// and left running, so the run ends before the agent restarts.
    /// </summary>
    public static CommandDocument AgentUpdate { get; } = new(
        DocumentSchema.CommandVersion,
        AgentUpdateId,
        AgentUpdateSpec.ActionTitle,
        Enabled: true,
        ExposeToHa: true,
        RunAsValues.System,
        new BuiltinAction(AgentUpdateSpec.ActionName),
        Description: "Downloads the installer of the newest release, verifies it and runs it silently; the agent restarts.",
        Icon: "mdi:update",
        Parameters: AgentUpdateSpec.Parameters,
        HaControl: null,
        TimeoutSeconds: 900,
        Concurrency: ConcurrencyModes.Exclusive,
        CooldownSeconds: 0,
        CaptureOutput: false,
        Origin: DocumentOrigins.Local);

    /// <summary>The id of the button that runs <c>power.shutdown</c> (D-056).</summary>
    public const string ShutdownId = "agent_power_shutdown";

    /// <summary>The id of the button that runs <c>power.restart</c> (D-056).</summary>
    public const string RestartId = "agent_power_restart";

    /// <summary>The id of the button that runs <c>power.sleep</c> (D-056).</summary>
    public const string SleepId = "agent_power_sleep";

    /// <summary>The id of the button that runs <c>power.hibernate</c> (D-056).</summary>
    public const string HibernateId = "agent_power_hibernate";

    /// <summary>The id of the button that runs <c>power.cancel</c> (D-056).</summary>
    public const string CancelPowerActionId = "agent_power_cancel";

    /// <summary>The id of the button that runs <c>session.lock</c> (D-056).</summary>
    public const string LockId = "agent_session_lock";

    /// <summary>The id of the button that runs <c>session.logoff</c> (D-056).</summary>
    public const string LogoffId = "agent_session_logoff";

    private const string ShutdownAction = "power.shutdown";
    private const string RestartAction = "power.restart";
    private const string SleepAction = "power.sleep";
    private const string HibernateAction = "power.hibernate";
    private const string LockAction = "session.lock";
    private const string LogoffAction = "session.logoff";

    private const int ImmediateTimeoutSeconds = 30;

    // A delayed run waits for its countdown, so the timeout has to outlast the longest delay.
    private const int DelayedTimeoutSeconds = PowerActionSpec.MaxDelaySeconds + 60;

    /// <summary>The button "Shut down"; like the other power and session buttons announced only when the platform provides its action (D-056).</summary>
    public static CommandDocument Shutdown { get; } = PowerButton(
        ShutdownId,
        "Shut down",
        "Shuts the computer down.",
        "mdi:power",
        RunAsValues.System,
        ShutdownAction,
        PowerActionSpec.ForceAndDelayParameters,
        DelayedTimeoutSeconds);

    /// <summary>The button "Restart" (D-056).</summary>
    public static CommandDocument Restart { get; } = PowerButton(
        RestartId,
        "Restart",
        "Restarts the computer.",
        "mdi:restart",
        RunAsValues.System,
        RestartAction,
        PowerActionSpec.ForceAndDelayParameters,
        DelayedTimeoutSeconds);

    /// <summary>The button "Sleep" (D-056).</summary>
    public static CommandDocument Sleep { get; } = PowerButton(
        SleepId,
        "Sleep",
        "Puts the computer to sleep.",
        "mdi:power-sleep",
        RunAsValues.System,
        SleepAction,
        PowerActionSpec.DelayParameters,
        DelayedTimeoutSeconds);

    /// <summary>The button "Hibernate" (D-056).</summary>
    public static CommandDocument Hibernate { get; } = PowerButton(
        HibernateId,
        "Hibernate",
        "Hibernates the computer.",
        "mdi:power-sleep",
        RunAsValues.System,
        HibernateAction,
        PowerActionSpec.DelayParameters,
        DelayedTimeoutSeconds);

    /// <summary>The button "Cancel pending power action" (D-056).</summary>
    public static CommandDocument CancelPowerAction { get; } = PowerButton(
        CancelPowerActionId,
        PowerActionSpec.CancelTitle,
        "Cancels the delayed shutdown, restart, sleep, hibernate or log off that is waiting.",
        "mdi:cancel",
        RunAsValues.System,
        PowerActionSpec.Cancel,
        parameters: null,
        ImmediateTimeoutSeconds);

    /// <summary>The button "Lock" (D-056).</summary>
    public static CommandDocument Lock { get; } = PowerButton(
        LockId,
        "Lock",
        "Locks the session of the logged-in user.",
        "mdi:lock",
        RunAsValues.User,
        LockAction,
        parameters: null,
        ImmediateTimeoutSeconds);

    /// <summary>The button "Log off" (D-056).</summary>
    public static CommandDocument Logoff { get; } = PowerButton(
        LogoffId,
        "Log off",
        "Logs the logged-in user off.",
        "mdi:logout",
        RunAsValues.User,
        LogoffAction,
        PowerActionSpec.ForceAndDelayParameters,
        DelayedTimeoutSeconds);

    /// <summary>All system commands.</summary>
    public static IReadOnlyList<CommandDocument> All { get; } =
    [
        Maintenance,
        Notify,
        MediaControl,
        MediaVolume,
        MediaMute,
        KeepAwake,
        AudioOutputDevice,
        AudioInputDevice,
        Shutdown,
        Restart,
        Sleep,
        Hibernate,
        CancelPowerAction,
        Lock,
        Logoff,
        AgentUpdate,
    ];

    /// <summary>Finds a system command.</summary>
    /// <param name="id">The command id.</param>
    /// <returns>The command, or null when the id is not a system command.</returns>
    public static CommandDocument? TryGet(string? id)
    {
        if (id is null)
        {
            return null;
        }

        return All.FirstOrDefault(command => string.Equals(command.Id, id, StringComparison.Ordinal));
    }

    /// <summary>
    /// The system commands that an agent with these features and built-in actions announces: the maintenance mode always, the commands
    /// that a feature needs only when the agent announces that feature, and the commands that depend on an optional built-in action
    /// (<see cref="RequiredAction"/>) only when the platform provides that action.
    /// </summary>
    /// <param name="features">The features of the agent; null or empty means none.</param>
    /// <param name="builtinActions">The built-in actions of the platform; null omits commands that require an action directly.</param>
    /// <returns>The commands, in the order of <see cref="All"/>.</returns>
    public static IReadOnlyList<CommandDocument> Announced(
        IReadOnlyList<string>? features,
        IBuiltinActionProvider? builtinActions = null)
    {
        return
        [
            .. All.Where(command =>
            {
                if (RequiredFeature(command) is { } requiredFeature)
                {
                    return features?.Contains(requiredFeature, StringComparer.Ordinal) == true;
                }

                if (RequiredAction(command) is { } requiredAction)
                {
                    return builtinActions?.Actions.Any(descriptor =>
                        string.Equals(descriptor.Name, requiredAction, StringComparison.Ordinal)) == true;
                }

                return true;
            }),
        ];
    }

    /// <summary>The feature a system command needs.</summary>
    /// <param name="command">A system command.</param>
    /// <returns>The feature; null when the command needs none.</returns>
    public static string? RequiredFeature(CommandDocument command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return command.Id switch
        {
            NotifyId => AgentFeatures.Notify,
            MediaControlId or MediaVolumeId or MediaMuteId => AgentFeatures.Media,
            AgentUpdateId => AgentFeatures.Update,
            _ => null,
        };
    }

    /// <summary>The built-in action a system command needs directly (when it is not gated by a feature).</summary>
    /// <param name="command">A system command.</param>
    /// <returns>The action name; null when the command needs none.</returns>
    public static string? RequiredAction(CommandDocument command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return command.Id switch
        {
            KeepAwakeId => PowerActionSpec.KeepAwake,
            AudioOutputDeviceId => AudioDeviceSpec.SetDefaultOutput,
            AudioInputDeviceId => AudioDeviceSpec.SetDefaultInput,
            ShutdownId => ShutdownAction,
            RestartId => RestartAction,
            SleepId => SleepAction,
            HibernateId => HibernateAction,
            CancelPowerActionId => PowerActionSpec.Cancel,
            LockId => LockAction,
            LogoffId => LogoffAction,
            _ => null,
        };
    }

    /// <summary>Tells whether an id belongs to a system command, so that a stored command must not use it.</summary>
    /// <param name="id">The id.</param>
    /// <returns>True when the id is reserved.</returns>
    public static bool IsReservedId(string? id)
    {
        return TryGet(id) is not null;
    }

    /// <summary>Tells whether a command is the maintenance switch.</summary>
    /// <param name="command">The command as the engine got it.</param>
    /// <returns>True for <see cref="Maintenance"/> itself.</returns>
    public static bool IsMaintenance(CommandDocument command)
    {
        return ReferenceEquals(command, Maintenance);
    }

    // Every parameter is optional: a press of the button runs with the defaults, an automation can still set them.
    private static CommandDocument PowerButton(
        string id,
        string name,
        string description,
        string icon,
        string runAs,
        string action,
        IReadOnlyList<ParameterDefinition>? parameters,
        int timeoutSeconds)
    {
        return new CommandDocument(
            DocumentSchema.CommandVersion,
            id,
            name,
            Enabled: true,
            ExposeToHa: true,
            runAs,
            new BuiltinAction(action),
            Description: description,
            Icon: icon,
            Parameters: parameters,
            HaControl: new HaControl(HaControlTypes.Button),
            TimeoutSeconds: timeoutSeconds,
            Concurrency: ConcurrencyModes.Exclusive,
            CooldownSeconds: 0,
            CaptureOutput: true,
            Origin: DocumentOrigins.Local);
    }
}
