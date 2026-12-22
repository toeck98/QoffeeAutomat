using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace QoffeeAutomat.SessionHost.Actions;

/// <summary>
/// The <see cref="IDesktopNativeApi"/> of a Windows desktop: <c>LockWorkStation</c>, <c>ExitWindowsEx</c>, the monitor
/// power broadcast, <c>SendInput</c> for media keys and the shell for programs and web addresses. It acts on the desktop
/// it runs on (it logs the user off and locks the screen); only the production wiring and the human check of T306 use it.
/// </summary>
public sealed class WindowsDesktopNativeApi : IDesktopNativeApi
{
    private const uint ExitLogOff = 0x00000000;
    private const uint ExitForce = 0x00000004;
    private const uint ExitForceIfHung = 0x00000010;

    // SHTDN_REASON_MAJOR_OTHER | SHTDN_REASON_MINOR_OTHER | SHTDN_REASON_FLAG_PLANNED
    private const uint PlannedReason = 0x80000000;

    private const uint WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;
    private const int MonitorOff = 2;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    private const uint InputKeyboard = 1;
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const ushort VkMediaNextTrack = 0xB0;
    private const ushort VkMediaPreviousTrack = 0xB1;
    private const ushort VkMediaStop = 0xB2;
    private const ushort VkMediaPlayPause = 0xB3;

    private readonly ISessionHostLog _log;

    /// <summary>Creates the desktop calls.</summary>
    /// <param name="log">The diagnostics log; null discards the diagnostics.</param>
    public WindowsDesktopNativeApi(ISessionHostLog? log = null)
    {
        _log = log ?? NullSessionHostLog.Instance;
    }

    /// <summary>
    /// The size of <c>INPUT</c> as it is handed to <c>SendInput</c>: 40 bytes in a 64-bit process and 28 bytes in a 32-bit one. Windows
    /// rejects every input when the size is wrong, so a test checks it (the structures themselves are private).
    /// </summary>
    public static int InputSize => Marshal.SizeOf<NativeMethods.Input>();

    /// <summary>The offset of the union in <c>INPUT</c>: 8 in a 64-bit process (the union holds a pointer-sized member) and 4 in a 32-bit one.</summary>
    public static int InputUnionOffset => Marshal.OffsetOf<NativeMethods.Input>(nameof(NativeMethods.Input.Data)).ToInt32();

    /// <summary>The size of <c>KEYBDINPUT</c>: 24 bytes in a 64-bit process and 16 bytes in a 32-bit one.</summary>
    public static int KeyboardInputSize => Marshal.SizeOf<NativeMethods.KeyboardInput>();

    /// <inheritdoc />
    public void LockWorkstation()
    {
        if (!NativeMethods.LockWorkStation())
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <inheritdoc />
    public void LogOff(bool force)
    {
        if (!NativeMethods.ExitWindowsEx(ExitLogOff | (force ? ExitForce : ExitForceIfHung), PlannedReason))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <inheritdoc />
    public void TurnDisplayOff()
    {
        // Posted, not sent: a window that does not answer must not hold the action back.
        if (!NativeMethods.PostMessageW(HwndBroadcast, WmSysCommand, new UIntPtr(ScMonitorPower), new IntPtr(MonitorOff)))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <inheritdoc />
    public void SendMediaKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        ushort virtualKey = key switch
        {
            "play_pause" => VkMediaPlayPause,
            "next" => VkMediaNextTrack,
            "previous" => VkMediaPreviousTrack,
            "stop" => VkMediaStop,
            _ => throw new InvalidOperationException($"'{key}' is not a media key."),
        };

        // Press and release in one call, so that no other input can come between them.
        NativeMethods.Input[] inputs =
        [
            KeyInput(virtualKey, KeyEventExtendedKey),
            KeyInput(virtualKey, KeyEventExtendedKey | KeyEventKeyUp),
        ];
        uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, InputSize);
        if (sent != inputs.Length)
        {
            // Zero is also what a blocked input looks like: the desktop is locked or a program with higher rights has the focus (UIPI).
            int error = Marshal.GetLastWin32Error();
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"Windows did not accept the media key {key}: SendInput inserted {sent} of {inputs.Length} inputs (Win32 error {error}); the desktop may be locked, or a program with higher rights has the focus.");
            _log.Warning(message);
            throw new Win32Exception(error, message);
        }
    }

    /// <inheritdoc />
    public void Launch(string path, string? arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
        };
        if (!string.IsNullOrEmpty(arguments))
        {
            info.Arguments = arguments;
        }

        // The shell may hand the document to a program that is running already, which gives no process object.
        using Process? started = Process.Start(info);
    }

    /// <inheritdoc />
    public void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        using Process? started = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }

    private static NativeMethods.Input KeyInput(ushort virtualKey, uint flags)
    {
        return new NativeMethods.Input
        {
            Type = InputKeyboard,
            Data = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput { VirtualKey = virtualKey, Flags = flags },
            },
        };
    }

    private static class NativeMethods
    {
#pragma warning disable CS0649 // The members that are not set here only give the native structures their layout; Windows reads them as zero.
        /// <summary><c>INPUT</c>: the type and the union, which is aligned to a pointer.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Input
        {
            public uint Type;
            public InputUnion Data;
        }

        /// <summary>The union of <c>INPUT</c>: all three members are declared, because the largest (<c>MOUSEINPUT</c>) gives it its size.</summary>
        [StructLayout(LayoutKind.Explicit)]
        internal struct InputUnion
        {
            [FieldOffset(0)]
            public MouseInput Mouse;

            [FieldOffset(0)]
            public KeyboardInput Keyboard;

            [FieldOffset(0)]
            public HardwareInput Hardware;
        }

        /// <summary><c>MOUSEINPUT</c>; never sent, it only sizes the union.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseInput
        {
            public int X;
            public int Y;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        /// <summary><c>KEYBDINPUT</c>.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyboardInput
        {
            public ushort VirtualKey;
            public ushort ScanCode;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        /// <summary><c>HARDWAREINPUT</c>; never sent.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct HardwareInput
        {
            public uint Message;
            public ushort ParameterLow;
            public ushort ParameterHigh;
        }
#pragma warning restore CS0649

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool LockWorkStation();

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ExitWindowsEx(uint flags, uint reason);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessageW(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint SendInput(uint count, [In] Input[] inputs, int size);
    }
}

/// <summary>The process table of this session: <see cref="Process"/> behind <see cref="IProcessControl"/>.</summary>
public sealed class SystemProcessControl : IProcessControl
{
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public int CurrentProcessId => Environment.ProcessId;

    /// <inheritdoc />
    public IReadOnlyList<int> FindByName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        int session;
        using (Process current = Process.GetCurrentProcess())
        {
            session = current.SessionId;
        }

        var ids = new List<int>();
        foreach (Process process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    // Other users' sessions are not ours to touch; their processes would refuse anyway.
                    if (process.SessionId == session)
                    {
                        ids.Add(process.Id);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // The process ended while it was inspected.
                }
            }
        }

        return ids;
    }

    /// <inheritdoc />
    public async Task<string?> KillTreeAsync(int processId, CancellationToken cancellationToken)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            process.Kill(entireProcessTree: true);

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(EndTimeout);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return null;
        }
        catch (ArgumentException)
        {
            // Gone already, which is what was asked for.
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return $"process {processId.ToString(System.Globalization.CultureInfo.InvariantCulture)} did not end in time";
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return exception.Message;
        }
    }

    /// <inheritdoc />
    public async Task<ProcessStopOutcome> StopAsync(IReadOnlyList<int> processIds, string stopMode, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processIds);

        if (processIds.Count == 0)
        {
            return new ProcessStopOutcome(0, 0, 0, 0);
        }

        int graceful = 0;
        int killed = 0;
        int remaining = 0;
        string? firstError = null;
        var pending = new List<int>(processIds);

        var waitTargets = new List<int>();
        var immediateKill = new List<int>();
        if (stopMode is not "kill")
        {
            foreach (int pid in pending)
            {
                try
                {
                    using Process process = Process.GetProcessById(pid);
                    if (process.HasExited)
                    {
                        graceful++;
                        continue;
                    }

                    bool requested = process.CloseMainWindow();
                    if (requested || stopMode == "graceful")
                    {
                        waitTargets.Add(pid);
                    }
                    else
                    {
                        immediateKill.Add(pid);
                    }
                }
                catch (ArgumentException)
                {
                    graceful++;
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    firstError ??= exception.Message;
                    immediateKill.Add(pid);
                }
            }

            if (waitTargets.Count > 0)
            {
                DateTime deadline = DateTime.UtcNow + timeout;
                while (waitTargets.Count > 0 && DateTime.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int index = waitTargets.Count - 1; index >= 0; index--)
                    {
                        if (HasExited(waitTargets[index]))
                        {
                            graceful++;
                            waitTargets.RemoveAt(index);
                        }
                    }

                    if (waitTargets.Count > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
                    }
                }

                for (int index = waitTargets.Count - 1; index >= 0; index--)
                {
                    if (HasExited(waitTargets[index]))
                    {
                        graceful++;
                        waitTargets.RemoveAt(index);
                    }
                }
            }

            pending = [.. immediateKill, .. waitTargets];
        }

        if (stopMode == "graceful")
        {
            remaining = pending.Count;
            return new ProcessStopOutcome(processIds.Count, graceful, killed, remaining, firstError);
        }

        foreach (int pid in pending)
        {
            string? failure = await KillTreeAsync(pid, cancellationToken).ConfigureAwait(false);
            if (failure is null)
            {
                killed++;
            }
            else
            {
                remaining++;
                firstError ??= failure;
            }
        }

        return new ProcessStopOutcome(processIds.Count, graceful, killed, remaining, firstError);
    }

    private static bool HasExited(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
