using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>A running G-Helper.</summary>
/// <param name="Id">The process id.</param>
/// <param name="ExePath">The path of its program; null when it cannot be read.</param>
public sealed record GHelperProcess(int Id, string? ExePath);

/// <summary>
/// What <see cref="GHelperController"/> needs from Windows, with the rights and in the session of the user. It decides nothing: which program is
/// started and which file is written is decided by the controller.
/// </summary>
public interface IGHelperNative
{
    /// <summary>The configuration file in the profile of the user (<c>%APPDATA%\GHelper</c>).</summary>
    string UserConfigPath { get; }

    /// <summary>The processes of G-Helper in the session of the user.</summary>
    /// <returns>The processes.</returns>
    IReadOnlyList<GHelperProcess> FindProcesses();

    /// <summary>The program that the startup task of the user runs.</summary>
    /// <returns>The path, or null when the user has no such task.</returns>
    string? FindStartupTaskExe();

    /// <summary>Whether a file exists.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True when it exists.</returns>
    bool FileExists(string path);

    /// <summary>Reads a file while another program may have it open.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The content; null when the file does not exist.</returns>
    byte[]? ReadFile(string path);

    /// <summary>Replaces a file atomically and keeps the previous one as a backup next to it.</summary>
    /// <param name="path">The path.</param>
    /// <param name="content">The new content.</param>
    void WriteFile(string path, byte[] content);

    /// <summary>Asks G-Helper to end through its named event, which newer versions have.</summary>
    /// <returns>False when the running version does not have it.</returns>
    bool SignalExit();

    /// <summary>Takes the request to end back, so that the next G-Helper does not end at once.</summary>
    void ResetExit();

    /// <summary>Ends a process of G-Helper.</summary>
    /// <param name="processId">The process.</param>
    /// <returns>False when the user may not end it because it runs elevated.</returns>
    bool Kill(int processId);

    /// <summary>Waits until no G-Helper runs in the session any more.</summary>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>False when one still runs.</returns>
    bool WaitForExit(TimeSpan timeout);

    /// <summary>Runs the startup task of the user, which starts G-Helper with the rights that the user gave it.</summary>
    /// <returns>False when the task could not be run.</returns>
    bool RunStartupTask();

    /// <summary>Starts G-Helper directly, without arguments and without a shell.</summary>
    /// <param name="exePath">The path of the program.</param>
    void StartProgram(string exePath);

    /// <summary>Waits until G-Helper runs in the session.</summary>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>False when it does not run.</returns>
    bool WaitForStart(TimeSpan timeout);
}

/// <summary>What <see cref="GHelperController.Query"/> found.</summary>
/// <param name="Installed">Whether G-Helper was found.</param>
/// <param name="ProcessId">Its process; null while it does not run.</param>
/// <param name="Source">How it was found, one of <see cref="GHelperSources"/>.</param>
/// <param name="ExePath">The path of the program.</param>
/// <param name="ConfigPath">The path of the configuration file.</param>
/// <param name="Config">The members of the configuration file; null when it cannot be read.</param>
/// <param name="Error">What is wrong; null when nothing is.</param>
public sealed record GHelperReading(
    bool Installed,
    int? ProcessId = null,
    string? Source = null,
    string? ExePath = null,
    string? ConfigPath = null,
    IReadOnlyDictionary<string, JsonElement>? Config = null,
    string? Error = null);

/// <summary>The outcome of <see cref="GHelperController.Apply"/>.</summary>
/// <param name="Success">Whether the configuration was written and G-Helper runs again.</param>
/// <param name="Message">What happened, or why it failed.</param>
/// <param name="ErrorCode">A QoffeeLink error code when it failed.</param>
/// <param name="BlockedProcessIds">The elevated processes that somebody with more rights has to end first; nothing was changed then.</param>
public sealed record GHelperWriteOutcome(bool Success, string Message, string? ErrorCode = null, IReadOnlyList<int>? BlockedProcessIds = null);

/// <summary>Finds G-Helper and changes its configuration in the session of the user; the SessionHost answers the agent with it.</summary>
public interface IGHelperService
{
    /// <summary>Finds G-Helper and reads its configuration.</summary>
    /// <param name="exePath">The path of the program from the agent settings; null finds it.</param>
    /// <param name="configPath">The path of the configuration file from the agent settings; null finds it.</param>
    /// <returns>What was found.</returns>
    GHelperReading Query(string? exePath, string? configPath);

    /// <summary>Stops G-Helper, merges members into its configuration file and starts it again.</summary>
    /// <param name="changes">The members to set; the value null removes a member.</param>
    /// <param name="exePath">The path of the program from the agent settings; null finds it.</param>
    /// <param name="configPath">The path of the configuration file from the agent settings; null finds it.</param>
    /// <returns>The outcome.</returns>
    GHelperWriteOutcome Apply(IReadOnlyDictionary<string, JsonElement> changes, string? exePath, string? configPath);
}

/// <summary>
/// The logic of <see cref="IGHelperService"/> without a native call (PLAN.md S11, D-057, T728). G-Helper keeps its configuration in memory and
/// writes it back a moment after each change, so the order matters: stop it, read the file again, merge, write, start it. Whatever goes wrong
/// after it was stopped, it is started again.
/// </summary>
public sealed class GHelperController : IGHelperService
{
    /// <summary>How long G-Helper may take to end by itself.</summary>
    public static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(8);

    /// <summary>How long Windows may take to end it.</summary>
    public static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long G-Helper may take to start.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    private readonly IGHelperNative _native;

    /// <summary>Creates the controller.</summary>
    /// <param name="native">The calls into Windows.</param>
    public GHelperController(IGHelperNative native)
    {
        ArgumentNullException.ThrowIfNull(native);
        _native = native;
    }

    /// <inheritdoc />
    public GHelperReading Query(string? exePath, string? configPath)
    {
        GHelperReading found = Locate(exePath, configPath);
        if (!found.Installed || found.ConfigPath is null)
        {
            return found;
        }

        (IReadOnlyDictionary<string, JsonElement>? config, string? problem) = ReadConfig(found.ConfigPath);
        return found with
        {
            Config = config,
            Error = found.Error ?? problem ?? (config is null ? "G-Helper has not written a configuration file yet: " + found.ConfigPath : null),
        };
    }

    /// <inheritdoc />
    public GHelperWriteOutcome Apply(IReadOnlyDictionary<string, JsonElement> changes, string? exePath, string? configPath)
    {
        ArgumentNullException.ThrowIfNull(changes);

        GHelperReading found = Locate(exePath, configPath);
        if (!found.Installed || found.ExePath is not { } exe || found.ConfigPath is not { } file)
        {
            return new GHelperWriteOutcome(false, found.Error ?? "G-Helper was not found on this PC.", ErrorCodes.BadRequest);
        }

        // A file that cannot be understood is left alone, and G-Helper keeps running.
        if (ReadConfig(file).Problem is { } unreadable)
        {
            return new GHelperWriteOutcome(false, unreadable, ErrorCodes.Internal);
        }

        if (Stop() is { } notStopped)
        {
            return notStopped;
        }

        string? failure = Write(file, changes);
        (bool started, bool byTask) = Start(exe);
        if (failure is not null)
        {
            return new GHelperWriteOutcome(false, failure, ErrorCodes.Internal);
        }

        if (!started)
        {
            return new GHelperWriteOutcome(false, "The configuration was written, but G-Helper did not start again: " + exe, ErrorCodes.Internal);
        }

        return new GHelperWriteOutcome(true, byTask
            ? "The configuration was written and G-Helper was restarted."
            : "The configuration was written and G-Helper was restarted without its startup task, so it has only the rights of the user.");
    }

    private GHelperReading Locate(string? exeSetting, string? configSetting)
    {
        IReadOnlyList<GHelperProcess> processes = _native.FindProcesses();
        int? processId = processes.Count > 0 ? processes[0].Id : null;
        string? source = null;
        string? exe = null;
        if (!string.IsNullOrWhiteSpace(exeSetting))
        {
            if (!GHelperPaths.IsValidExePath(exeSetting))
            {
                return new GHelperReading(false, Error: "The path of G-Helper in the agent settings does not name GHelper.exe on a local drive.");
            }

            if (!_native.FileExists(exeSetting))
            {
                return new GHelperReading(false, Error: "The path of G-Helper in the agent settings does not exist: " + exeSetting);
            }

            (exe, source) = (exeSetting, GHelperSources.Settings);
        }
        else if (processes.FirstOrDefault(process => GHelperPaths.IsValidExePath(process.ExePath)) is { } running)
        {
            (exe, source, processId) = (running.ExePath, GHelperSources.Process, running.Id);
        }
        else if (_native.FindStartupTaskExe() is { } task && GHelperPaths.IsValidExePath(task) && _native.FileExists(task))
        {
            (exe, source) = (task, GHelperSources.Task);
        }

        if (exe is null && processId is null)
        {
            return new GHelperReading(false, Error: "G-Helper was not found: it does not run and has no startup task. Set its path in the agent settings.");
        }

        string? file;
        if (!string.IsNullOrWhiteSpace(configSetting))
        {
            if (!GHelperPaths.IsValidConfigPath(configSetting))
            {
                return new GHelperReading(true, processId, source, exe, Error: "The path of the configuration in the agent settings does not name a .json file on a local drive.");
            }

            file = configSetting;
        }
        else
        {
            file = exe is not null && GHelperPaths.ConfigNextTo(exe) is { } portable && _native.FileExists(portable) ? portable : _native.UserConfigPath;
        }

        return new GHelperReading(
            true,
            processId,
            source ?? GHelperSources.Process,
            exe,
            file,
            Error: exe is null ? "G-Helper runs, but Windows does not tell where its program is. Set its path in the agent settings." : null);
    }

    private (IReadOnlyDictionary<string, JsonElement>? Config, string? Problem) ReadConfig(string path)
    {
        try
        {
            byte[]? content = _native.ReadFile(path);
            if (content is null)
            {
                return (null, null);
            }

            return content.Length > GHelperConfigFile.MaxBytes
                ? (null, "The configuration of G-Helper is too large: " + path)
                : (GHelperConfigFile.Parse(content), null);
        }
        catch (JsonException exception)
        {
            return (null, $"The configuration of G-Helper is not valid JSON ({path}): {exception.Message}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, "The configuration of G-Helper cannot be read: " + exception.Message);
        }
    }

    /// <summary>Ends every G-Helper of the session; the answer is null when none runs any more.</summary>
    private GHelperWriteOutcome? Stop()
    {
        if (_native.FindProcesses().Count == 0)
        {
            return null;
        }

        if (_native.SignalExit())
        {
            try
            {
                if (_native.WaitForExit(ExitTimeout))
                {
                    return null;
                }
            }
            finally
            {
                _native.ResetExit();
            }
        }

        int[] blocked = [.. _native.FindProcesses().Where(process => !_native.Kill(process.Id)).Select(process => process.Id)];
        if (blocked.Length > 0)
        {
            return new GHelperWriteOutcome(
                false,
                "G-Helper runs as administrator and did not end when it was asked to.",
                ErrorCodes.ElevationUnavailable,
                blocked);
        }

        return _native.WaitForExit(KillTimeout)
            ? null
            : new GHelperWriteOutcome(false, "G-Helper could not be stopped.", ErrorCodes.Timeout);
    }

    private string? Write(string path, IReadOnlyDictionary<string, JsonElement> changes)
    {
        // G-Helper may have written its last changes while it ended, so the file is read again.
        (IReadOnlyDictionary<string, JsonElement>? config, string? problem) = ReadConfig(path);
        if (problem is not null)
        {
            return problem;
        }

        try
        {
            _native.WriteFile(path, GHelperConfigFile.Merge(config ?? new Dictionary<string, JsonElement>(), changes));
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "The configuration of G-Helper cannot be written: " + exception.Message;
        }
    }

    private (bool Started, bool ByTask) Start(string exe)
    {
        // The task only counts when it starts the very program that was found: it may belong to another copy.
        if (string.Equals(_native.FindStartupTaskExe(), exe, StringComparison.OrdinalIgnoreCase)
            && _native.RunStartupTask()
            && _native.WaitForStart(StartTimeout))
        {
            return (true, true);
        }

        try
        {
            _native.StartProgram(exe);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (false, false);
        }

        return (_native.WaitForStart(StartTimeout), false);
    }
}
