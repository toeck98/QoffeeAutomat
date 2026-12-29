using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using QoffeeAutomat.Core.GHelper;

namespace QoffeeAutomat.SessionHost.Actions;

/// <summary>
/// The <see cref="IGHelperNative"/> of the SessionHost (PLAN.md S11, D-057, T728): processes, files, the exit event of G-Helper and the Task
/// Scheduler, all with the rights of the logged-in user. Only processes of this Windows session count, because G-Helper also starts itself as
/// SYSTEM in session 0 for its charge limit task.
/// </summary>
public sealed class WindowsGHelperNative : IGHelperNative
{
    private const string ProcessName = "GHelper";
    private const string ExitEventName = @"Global\GHelperApp-Exit";
    private const string LegacyTaskName = "GHelper";
    private const string BackupSuffix = ".qoffeeautomat.bak";
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaxPath = 32768;
    private const int ExecutableAction = 0;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TaskCacheLifetime = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly ISessionHostLog _log;
    private readonly int _sessionId;
    private (string Name, string ExePath)? _task;
    private long _taskRead;
    private bool _taskKnown;

    /// <summary>Creates the native part.</summary>
    /// <param name="log">The diagnostics log.</param>
    public WindowsGHelperNative(ISessionHostLog log)
    {
        ArgumentNullException.ThrowIfNull(log);

        _log = log;
        using Process current = Process.GetCurrentProcess();
        _sessionId = current.SessionId;
    }

    /// <inheritdoc />
    public string UserConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GHelper",
        GHelperPaths.ConfigFileName);

    /// <inheritdoc />
    public IReadOnlyList<GHelperProcess> FindProcesses()
    {
        var found = new List<GHelperProcess>();
        foreach (Process process in Process.GetProcessesByName(ProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == _sessionId)
                    {
                        found.Add(new GHelperProcess(process.Id, ImagePathOf(process.Id)));
                    }
                }
                catch (InvalidOperationException)
                {
                    // It ended in the meantime.
                }
            }
        }

        return found;
    }

    /// <inheritdoc />
    public string? FindStartupTaskExe()
    {
        return StartupTask()?.ExePath;
    }

    /// <inheritdoc />
    public bool FileExists(string path)
    {
        return File.Exists(path);
    }

    /// <inheritdoc />
    public byte[]? ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // One byte more than allowed is enough for the caller to see that the file is too large.
            byte[] content = new byte[Math.Min(stream.Length, GHelperConfigFile.MaxBytes + 1L)];
            int length = stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
            return length == content.Length ? content : content[..length];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void WriteFile(string path, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                File.Replace(temporary, path, path + BackupSuffix, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <inheritdoc />
    public bool SignalExit()
    {
        return WithExitEvent(exit => exit.Set());
    }

    /// <inheritdoc />
    public void ResetExit()
    {
        WithExitEvent(exit => exit.Reset());
    }

    /// <inheritdoc />
    public bool Kill(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            process.Kill();
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // It ended in the meantime.
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool WaitForExit(TimeSpan timeout)
    {
        return WaitUntil(() => FindProcesses().Count == 0, timeout);
    }

    /// <inheritdoc />
    public bool RunStartupTask()
    {
        if (StartupTask() is not { } task)
        {
            return false;
        }

        return UseScheduler(folder =>
        {
            dynamic registered = folder.GetTask(task.Name);
            registered.Run(null);
            return true;
        });
    }

    /// <inheritdoc />
    public void StartProgram(string exePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);

        using Process? started = Process.Start(new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath),
        });
    }

    /// <inheritdoc />
    public bool WaitForStart(TimeSpan timeout)
    {
        return WaitUntil(() => FindProcesses().Count > 0, timeout);
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(PollInterval);
        }

        return true;
    }

    private static bool WithExitEvent(Action<EventWaitHandle> use)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            if (!EventWaitHandle.TryOpenExisting(ExitEventName, out EventWaitHandle? exit))
            {
                return false;
            }

            using (exit)
            {
                use(exit);
                return true;
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // An elevated G-Helper made the event, and the user may not set it.
            return false;
        }
    }

    private static string? ImagePathOf(int processId)
    {
        IntPtr process = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            char[] buffer = new char[MaxPath];
            uint size = (uint)buffer.Length;
            return NativeMethods.QueryFullProcessImageNameW(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    /// <summary>The startup task of the user. Newer versions put the SID of the user into its name; the old name is shared by all users.</summary>
    private (string Name, string ExePath)? StartupTask()
    {
        lock (_gate)
        {
            if (_taskKnown && Stopwatch.GetElapsedTime(_taskRead) < TaskCacheLifetime)
            {
                return _task;
            }

            _task = ReadStartupTask();
            _taskRead = Stopwatch.GetTimestamp();
            _taskKnown = true;
            return _task;
        }
    }

    private (string Name, string ExePath)? ReadStartupTask()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string? sid = identity.User?.Value;
        string userName = identity.Name;

        (string Name, string ExePath)? found = null;
        UseScheduler(folder =>
        {
            foreach (string name in sid is null ? [LegacyTaskName] : new[] { LegacyTaskName + "_" + sid, LegacyTaskName })
            {
                if (ReadTask(folder, name, sid, userName) is { } exePath)
                {
                    found = (name, exePath);
                    return true;
                }
            }

            return false;
        });
        return found;
    }

    private static string? ReadTask(dynamic folder, string name, string? sid, string userName)
    {
        dynamic definition;
        try
        {
            definition = folder.GetTask(name).Definition;
        }
        catch (Exception exception) when (exception is COMException or FileNotFoundException or UnauthorizedAccessException)
        {
            // There is no such task, or it belongs to somebody else.
            return null;
        }

        string? owner = definition.Principal.UserId as string;
        if (!IsUser(owner, sid, userName))
        {
            return null;
        }

        foreach (dynamic action in definition.Actions)
        {
            if ((int)action.Type == ExecutableAction && action.Path is string { Length: > 0 } path)
            {
                return Environment.ExpandEnvironmentVariables(path).Trim('"');
            }
        }

        return null;
    }

    /// <summary>The Task Scheduler reports the user as a SID, as <c>DOMAIN\user</c> or as <c>user</c>.</summary>
    private static bool IsUser(string? owner, string? sid, string userName)
    {
        return !string.IsNullOrEmpty(owner)
            && (string.Equals(owner, sid, StringComparison.OrdinalIgnoreCase)
                || string.Equals(owner, userName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(owner, userName[(userName.LastIndexOf('\\') + 1)..], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Works with the root folder of the Task Scheduler over its automation interface, which needs no extra package.</summary>
    private bool UseScheduler(Func<dynamic, bool> use)
    {
        object? service = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("Schedule.Service");
            service = type is null ? null : Activator.CreateInstance(type);
            if (service is null)
            {
                return false;
            }

            dynamic scheduler = service;
            scheduler.Connect();
            return use(scheduler.GetFolder("\\"));
        }
        catch (Exception exception) when (exception is COMException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or InvalidCastException
            or PlatformNotSupportedException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            _log.Warning("The Task Scheduler could not be used for G-Helper: " + exception.Message);
            return false;
        }
        finally
        {
            if (service is not null && Marshal.IsComObject(service))
            {
                Marshal.ReleaseComObject(service);
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] imageName, ref uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);
    }
}
