using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace QoffeeAutomat.SessionHost.Ipc;

/// <summary>Decides whether the process on the other end of the pipe is the agent (PLAN.md S09 item 7).</summary>
public interface IPipeServerVerifier
{
    /// <summary>Checks the server of a connected client pipe.</summary>
    /// <param name="pipe">The connected pipe.</param>
    /// <returns>Null when the server is the agent; otherwise why it is not.</returns>
    string? Verify(NamedPipeClientStream pipe);
}

/// <summary>Compares file system paths of executables the way Windows does.</summary>
internal static class ExecutablePaths
{
    /// <summary>Tells whether two paths name the same file, ignoring case on Windows and relative parts such as <c>..</c>.</summary>
    /// <param name="left">The first path.</param>
    /// <param name="right">The second path.</param>
    /// <returns>True when both are not empty and name the same file.</returns>
    public static bool AreSame(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }
}

/// <summary>What the operating system reported about the server end of a connected session pipe.</summary>
/// <param name="ProcessId">The server process id, or null when the pipe handle could not be queried.</param>
/// <param name="SessionId">The session id of the server process from the pipe handle, or null when it could not be queried.</param>
/// <param name="PipeOwnerSid">The owner SID of the pipe object itself, or null when it could not be read.</param>
/// <param name="ProcessOpened">Whether the server process could be opened with <c>PROCESS_QUERY_LIMITED_INFORMATION</c>.</param>
/// <param name="ProcessOpenAccessDenied">Whether opening the server process failed with <c>ERROR_ACCESS_DENIED</c> (normal for a standard user inspecting a SYSTEM service).</param>
/// <param name="ImagePath">The executable path of the server process when it could be opened.</param>
/// <param name="TokenUserSid">The token user SID of the server process when its token could be read.</param>
public sealed record PipeServerIdentity(
    uint? ProcessId,
    uint? SessionId,
    string? PipeOwnerSid,
    bool ProcessOpened,
    bool ProcessOpenAccessDenied,
    string? ImagePath,
    string? TokenUserSid);

/// <summary>
/// The <see cref="IPipeServerVerifier"/> backed by Windows: the server must run in the services session 0 (read from
/// the pipe handle itself via <c>GetNamedPipeServerSessionId</c>, which works without opening the SYSTEM process), and
/// the pipe object must be owned by SYSTEM. When the SessionHost is also permitted to open the server process, its
/// image must be the agent executable and its token user must be SYSTEM. An unelevated user in an interactive session
/// gets <c>ERROR_ACCESS_DENIED</c> when opening a LocalSystem service process, in which case session 0 plus the
/// kernel-verified SYSTEM owner of the pipe prove the server is the service.
/// </summary>
public sealed class NativePipeServerVerifier : IPipeServerVerifier
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const int MaxPath = 32768;
    private const uint SeKernelObject = 6;
    private const uint OwnerSecurityInformation = 0x00000001;
    private const int ErrorAccessDenied = 5;
    private const string LocalSystemSid = "S-1-5-18";

    private readonly string _agentImagePath;

    /// <summary>Creates the verifier.</summary>
    /// <param name="agentImagePath">The executable of the agent.</param>
    public NativePipeServerVerifier(string agentImagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentImagePath);
        _agentImagePath = agentImagePath;
    }

    /// <summary>Evaluates the operating system identity of the pipe server against the expected agent image path.</summary>
    /// <param name="identity">The identity reported by the operating system.</param>
    /// <param name="agentImagePath">The expected executable path of the agent.</param>
    /// <returns>Null when the server is trusted; otherwise why it is not.</returns>
    public static string? Evaluate(PipeServerIdentity identity, string agentImagePath)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentImagePath);

        if (identity.ProcessId is not { } processId)
        {
            return "the server process of the pipe is unknown.";
        }

        if (identity.SessionId is not 0)
        {
            return $"the server process {processId} does not run in the services session.";
        }

        if (identity.PipeOwnerSid is not null && !string.Equals(identity.PipeOwnerSid, LocalSystemSid, StringComparison.Ordinal))
        {
            return $"the session pipe is not owned by SYSTEM (owner is '{identity.PipeOwnerSid}').";
        }

        if (identity.ProcessOpened)
        {
            if (!ExecutablePaths.AreSame(identity.ImagePath, agentImagePath))
            {
                return $"the server process {processId} is not the agent (its image is '{identity.ImagePath ?? "unknown"}').";
            }

            // The token of a SYSTEM process is not readable for a standard user; where it can be read it must belong to SYSTEM.
            if (identity.TokenUserSid is not null && !string.Equals(identity.TokenUserSid, LocalSystemSid, StringComparison.Ordinal))
            {
                return $"the server process {processId} does not run as SYSTEM.";
            }

            return null;
        }

        // An unelevated user token in an interactive session cannot OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) on a
        // LocalSystem service in session 0 (ERROR_ACCESS_DENIED). In that case, session 0 from the pipe handle plus the
        // SYSTEM owner SID on the pipe object itself are kernel-enforced proof that the server runs as LocalSystem.
        if (identity.ProcessOpenAccessDenied && string.Equals(identity.PipeOwnerSid, LocalSystemSid, StringComparison.Ordinal))
        {
            return null;
        }

        return $"the server process {processId} cannot be inspected.";
    }

    /// <inheritdoc />
    public string? Verify(NamedPipeClientStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint processId))
        {
            return Evaluate(new PipeServerIdentity(null, null, null, false, false, null, null), _agentImagePath);
        }

        uint? sessionId = NativeMethods.GetNamedPipeServerSessionId(pipe.SafePipeHandle, out uint serverSessionId)
            ? serverSessionId
            : null;
        string? pipeOwnerSid = QueryPipeOwnerSid(pipe.SafePipeHandle);

        if (sessionId is not 0 || (pipeOwnerSid is not null && !string.Equals(pipeOwnerSid, LocalSystemSid, StringComparison.Ordinal)))
        {
            return Evaluate(new PipeServerIdentity(processId, sessionId, pipeOwnerSid, false, false, null, null), _agentImagePath);
        }

        IntPtr process = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, processId);
        int openError = process == IntPtr.Zero ? Marshal.GetLastPInvokeError() : 0;
        if (process == IntPtr.Zero)
        {
            return Evaluate(
                new PipeServerIdentity(
                    processId,
                    sessionId,
                    pipeOwnerSid,
                    ProcessOpened: false,
                    ProcessOpenAccessDenied: openError == ErrorAccessDenied,
                    ImagePath: null,
                    TokenUserSid: null),
                _agentImagePath);
        }

        try
        {
            string? image = QueryImagePath(process);
            string? owner = QueryTokenUserSid(process);
            return Evaluate(
                new PipeServerIdentity(
                    processId,
                    sessionId,
                    pipeOwnerSid,
                    ProcessOpened: true,
                    ProcessOpenAccessDenied: false,
                    ImagePath: image,
                    TokenUserSid: owner),
                _agentImagePath);
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }

    private static string? QueryPipeOwnerSid(SafePipeHandle pipeHandle)
    {
        uint status = NativeMethods.GetSecurityInfo(
            pipeHandle,
            SeKernelObject,
            OwnerSecurityInformation,
            out IntPtr ownerSid,
            out _,
            out _,
            out _,
            out IntPtr securityDescriptor);
        if (status != 0)
        {
            return null;
        }

        try
        {
            return ownerSid == IntPtr.Zero ? null : new SecurityIdentifier(ownerSid).Value;
        }
        finally
        {
            if (securityDescriptor != IntPtr.Zero)
            {
                _ = NativeMethods.LocalFree(securityDescriptor);
            }
        }
    }

    private static string? QueryImagePath(IntPtr process)
    {
        char[] buffer = new char[MaxPath];
        uint size = (uint)buffer.Length;
        return NativeMethods.QueryFullProcessImageNameW(process, 0, buffer, ref size)
            ? new string(buffer, 0, (int)size)
            : null;
    }

    private static string? QueryTokenUserSid(IntPtr process)
    {
        if (!NativeMethods.OpenProcessToken(process, TokenQuery, out IntPtr token))
        {
            return null;
        }

        try
        {
            NativeMethods.GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out int needed);
            if (needed <= 0)
            {
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, TokenUserClass, buffer, needed, out _))
                {
                    return null;
                }

                // TOKEN_USER starts with the pointer to the SID.
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                return new SecurityIdentifier(sid).Value;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint serverSessionId);

        [DllImport("advapi32.dll", SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetSecurityInfo(
            SafePipeHandle handle,
            uint objectType,
            uint securityInfo,
            out IntPtr owner,
            out IntPtr group,
            out IntPtr dacl,
            out IntPtr sacl,
            out IntPtr securityDescriptor);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr LocalFree(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] imageName, ref uint size);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr information, int length, out int returned);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);
    }
}
