using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Windows.Actions;

/// <summary>
/// Service-side fallback implementation of <c>process.stop</c> on Windows (D-052, T721). Used when no interactive
/// SessionHost is connected or when a standard user token cannot terminate an elevated process (e.g. an app launched
/// with <c>runAs: user_elevated</c>).
/// </summary>
internal static class WindowsProcessStop
{
    public static async ValueTask<ExecutionResult> ExecuteAsync(
        IReadOnlyDictionary<string, object> variables,
        CancellationToken cancellationToken)
    {
        string? rawName = BuiltinActionVariables.GetString(variables, ProcessStopSpec.ProcessName);
        if (string.IsNullOrWhiteSpace(rawName)
            || rawName.Length > ProcessStopSpec.MaxProcessNameLength
            || rawName.Any(c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || c <= 0x1F))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "ProcessName must be a bare image name without path separators, wildcards or control characters.");
        }

        string stopMode = BuiltinActionVariables.GetString(variables, ProcessStopSpec.StopMode) ?? AppStopModes.GracefulThenKill;
        if (!AppStopModes.All.Contains(stopMode, StringComparer.Ordinal))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "StopMode must be graceful_then_kill, graceful or kill.");
        }

        long timeoutSeconds = BuiltinActionVariables.GetLong(variables, ProcessStopSpec.TimeoutSeconds) ?? ProcessStopSpec.DefaultTimeoutSeconds;
        if (timeoutSeconds is < ProcessStopSpec.MinTimeoutSeconds or > ProcessStopSpec.MaxTimeoutSeconds)
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, $"TimeoutSeconds must be between {ProcessStopSpec.MinTimeoutSeconds} and {ProcessStopSpec.MaxTimeoutSeconds}.");
        }

        string normalized = AppNames.StripExeExtension(rawName.Trim());
        int self = Environment.ProcessId;
        var matched = new List<int>();
        foreach (Process process in Process.GetProcessesByName(normalized))
        {
            using (process)
            {
                try
                {
                    if (process.Id != self)
                    {
                        matched.Add(process.Id);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // Process exited while enumerating.
                }
            }
        }

        if (matched.Count == 0)
        {
            return new ExecutionResult(0, FormatOutcome(normalized, stopMode, 0, 0, 0, 0), string.Empty);
        }

        int graceful = 0;
        int killed = 0;
        int remaining = 0;
        string? firstError = null;
        List<int> pending = [.. matched];

        if (stopMode != AppStopModes.Kill)
        {
            var waitTargets = new List<int>();
            var immediateKill = new List<int>();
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
                    if (requested || stopMode == AppStopModes.Graceful)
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
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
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

        if (stopMode == AppStopModes.Graceful)
        {
            remaining = pending.Count;
        }
        else
        {
            foreach (int pid in pending)
            {
                try
                {
                    using Process process = Process.GetProcessById(pid);
                    process.Kill(entireProcessTree: true);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    limit.CancelAfter(TimeSpan.FromSeconds(5));
                    await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                    killed++;
                }
                catch (ArgumentException)
                {
                    killed++;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    remaining++;
                    firstError ??= $"process {pid.ToString(CultureInfo.InvariantCulture)} did not end in time";
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    remaining++;
                    firstError ??= exception.Message;
                }
            }
        }

        string json = FormatOutcome(normalized, stopMode, matched.Count, graceful, killed, remaining);
        return remaining == 0
            ? new ExecutionResult(0, json, string.Empty)
            : new ExecutionResult(1, json, firstError ?? $"{remaining.ToString(CultureInfo.InvariantCulture)} process(es) named '{normalized}' could not be stopped.");
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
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

    private static string FormatOutcome(string processName, string stopMode, int matched, int graceful, int killed, int remaining)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("processName", processName);
            writer.WriteString("stopMode", stopMode);
            writer.WriteNumber("matched", matched);
            writer.WriteNumber("stopped", graceful + killed);
            writer.WriteNumber("graceful", graceful);
            writer.WriteNumber("killed", killed);
            writer.WriteNumber("remaining", remaining);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
