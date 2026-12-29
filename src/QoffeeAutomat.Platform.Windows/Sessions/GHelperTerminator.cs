using System.ComponentModel;
using System.Diagnostics;
using QoffeeAutomat.Core.GHelper;

namespace QoffeeAutomat.Platform.Windows.Sessions;

/// <summary>Ends a G-Helper that runs elevated, which the SessionHost may not do with the rights of the user; a seam for tests.</summary>
public interface IGHelperTerminator
{
    /// <summary>Ends a process when it really is G-Helper in the given session.</summary>
    /// <param name="processId">The process that the SessionHost named.</param>
    /// <param name="sessionId">The session of the SessionHost.</param>
    /// <returns>The path of the program that was ended; null when the process is something else or could not be ended.</returns>
    string? Terminate(int processId, int sessionId);
}

/// <summary>
/// The <see cref="IGHelperTerminator"/> of the service (PLAN.md S09, D-057, T728). It trusts nothing that the SessionHost says: the session and
/// the image path of the process come from Windows, and only a <c>GHelper.exe</c> in the session of the SessionHost is ended. It asks through the
/// named event of G-Helper first, so that G-Helper can write its configuration, and ends the process only when that has no effect.
/// </summary>
public sealed class GHelperTerminator : IGHelperTerminator
{
    /// <summary>The named event that ends G-Helper; a protocol of G-Helper, not of QoffeeAutomat.</summary>
    public const string ExitEventName = @"Global\GHelperApp-Exit";

    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public string? Terminate(int processId, int sessionId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);

            // The open handle keeps Windows from giving the id to another process between the check and the end.
            _ = process.SafeHandle;
            string? path = process.MainModule?.FileName;
            if (process.SessionId != sessionId || !GHelperPaths.IsValidExePath(path))
            {
                return null;
            }

            if (AskToEnd(process))
            {
                return path;
            }

            process.Kill();
            return process.WaitForExit(KillTimeout) ? path : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It ended in the meantime, or Windows protects it.
            return null;
        }
    }

    private static bool AskToEnd(Process process)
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
                exit.Set();
                try
                {
                    return process.WaitForExit(ExitTimeout);
                }
                finally
                {
                    // The event stays set until it is reset, and the next G-Helper would end at once.
                    exit.Reset();
                }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
