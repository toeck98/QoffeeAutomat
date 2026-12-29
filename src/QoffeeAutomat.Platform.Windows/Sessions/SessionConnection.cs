using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Execution;
using QoffeeAutomat.Core.Execution.PowerShell;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Platform.Windows.Sessions;

/// <summary>Raised when the SessionHost reports metric values.</summary>
public sealed class SessionMetricsEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="message">The <c>metrics_state</c> message.</param>
    public SessionMetricsEventArgs(SessionMetricsStateMessage message)
    {
        Message = message;
    }

    /// <summary>The <c>metrics_state</c> message.</summary>
    public SessionMetricsStateMessage Message { get; }
}

/// <summary>Raised when the SessionHost reports the options of the metrics whose options are not fixed (T713).</summary>
public sealed class SessionMetricOptionsEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="options">The options by metric id, as reported.</param>
    public SessionMetricOptionsEventArgs(IReadOnlyDictionary<string, IReadOnlyList<string>> options)
    {
        Options = options;
    }

    /// <summary>The options by metric id.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Options { get; }
}

/// <summary>Raised when the SessionHost reports that something happened in the session.</summary>
public sealed class SessionHostEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="message">The <c>event</c> message.</param>
    public SessionHostEventArgs(SessionEventMessage message)
    {
        Message = message;
    }

    /// <summary>The <c>event</c> message.</summary>
    public SessionEventMessage Message { get; }
}

/// <summary>Raised when the SessionHost asks to pause or resume the commands of the agent.</summary>
public sealed class SessionPauseRequestedEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="paused">The wanted value of the global pause flag.</param>
    public SessionPauseRequestedEventArgs(bool paused)
    {
        Paused = paused;
    }

    /// <summary>The wanted value of the global pause flag.</summary>
    public bool Paused { get; }
}

/// <summary>Raised when the user chose Check for updates or Install update in the tray menu (T726).</summary>
public sealed class SessionTrayUpdateActionEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="action">One of <see cref="SessionTrayUpdateActions"/>.</param>
    public SessionTrayUpdateActionEventArgs(string action)
    {
        Action = action;
    }

    /// <summary>One of <see cref="SessionTrayUpdateActions"/>.</summary>
    public string Action { get; }
}

/// <summary>Raised when the SessionHost asks for a single-use login token (T711).</summary>
public sealed class SessionLoginTokenRequestedEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="requestId">The id of the request; the answer carries it.</param>
    public SessionLoginTokenRequestedEventArgs(string requestId)
    {
        RequestId = requestId;
    }

    /// <summary>The id of the request.</summary>
    public string RequestId { get; }
}

/// <summary>Raised when the SessionHost reports the outcome of a hotkey registration (T708).</summary>
public sealed class SessionHotkeyStateEventArgs : EventArgs
{
    /// <summary>Creates the arguments.</summary>
    /// <param name="message">The <c>hotkey_state</c> message.</param>
    public SessionHotkeyStateEventArgs(SessionHotkeyStateMessage message)
    {
        Message = message;
    }

    /// <summary>The <c>hotkey_state</c> message.</summary>
    public SessionHotkeyStateMessage Message { get; }
}

/// <summary>
/// The agent's end of an established session pipe: the SessionHost of one session after its handshake. It sends
/// <c>run</c> messages and delivers the <c>run_output</c> and <c>run_result</c> messages to the waiting caller,
/// forwards cancellation (<c>cancel</c>) and ends all waiting runs with <see cref="ErrorCodes.NoSession"/> when the
/// pipe breaks. Writes are serialised so frames never interleave.
/// </summary>
public sealed class SessionConnection : IDisposable
{
    /// <summary>The default for how long a cancelled run waits for the session helper to report that the process tree is gone.</summary>
    public static readonly TimeSpan DefaultCancelGrace = TimeSpan.FromSeconds(15);

    private readonly Stream _stream;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly TimeSpan _cancelGrace;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingRun> _runs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SessionMessage>> _requests = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopToken;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _runCounter;
    private int _closing;
    private volatile IReadOnlyDictionary<string, IReadOnlyList<string>> _metricOptions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>Creates the connection; call <see cref="Start"/> to begin reading.</summary>
    /// <param name="stream">The connected pipe, after the handshake.</param>
    /// <param name="hello">The <c>hello</c> of the SessionHost.</param>
    /// <param name="peer">The verified client process.</param>
    /// <param name="time">The clock for the cancellation grace period.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cancelGrace">How long to wait for the result of a cancelled run; null uses <see cref="DefaultCancelGrace"/>.</param>
    public SessionConnection(
        Stream stream,
        SessionHelloMessage hello,
        PipePeer peer,
        TimeProvider time,
        ILogger logger,
        TimeSpan? cancelGrace = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(hello);
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _stream = stream;
        _time = time;
        _logger = logger;
        _cancelGrace = cancelGrace ?? DefaultCancelGrace;
        _stopToken = _stop.Token;
        Hello = hello;
        SessionId = peer.SessionId;
        ProcessId = peer.ProcessId;
    }

    /// <summary>Raised when the SessionHost reports metric values. Handlers must return quickly.</summary>
    public event EventHandler<SessionMetricsEventArgs>? MetricsStateReceived;

    /// <summary>Raised when the SessionHost reports the options of the metrics with dynamic options (T713). Handlers must return quickly.</summary>
    public event EventHandler<SessionMetricOptionsEventArgs>? MetricOptionsReceived;

    /// <summary>Raised when the SessionHost reports an event of the session. Handlers must return quickly.</summary>
    public event EventHandler<SessionHostEventArgs>? EventReceived;

    /// <summary>Raised when the user chose Pause commands or Resume commands in the tray menu (T310). Handlers must return quickly.</summary>
    public event EventHandler<SessionPauseRequestedEventArgs>? PauseRequested;

    /// <summary>Raised when the user chose Check for updates or Install update in the tray menu (T726). Handlers must return quickly.</summary>
    public event EventHandler<SessionTrayUpdateActionEventArgs>? TrayUpdateActionRequested;

    /// <summary>Raised when the user chose Open UI in the tray menu and the SessionHost asks for a login token (T711). Handlers must return quickly.</summary>
    public event EventHandler<SessionLoginTokenRequestedEventArgs>? LoginTokenRequested;

    /// <summary>Raised when the SessionHost reports which hotkeys it could register (T708). Handlers must return quickly.</summary>
    public event EventHandler<SessionHotkeyStateEventArgs>? HotkeyStateReceived;

    /// <summary>
    /// The options of the metrics with dynamic options that the SessionHost reported last (<c>metric_options</c>, T713); empty until
    /// it reports. A listener that attaches later reads this first, so that a message that arrived before it is not lost.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> MetricOptions => _metricOptions;

    /// <summary>The <c>hello</c> of the SessionHost.</summary>
    public SessionHelloMessage Hello { get; }

    /// <summary>The Windows session, as reported by the operating system for the client process.</summary>
    public int SessionId { get; }

    /// <summary>The process id of the SessionHost, as reported by the operating system.</summary>
    public int ProcessId { get; }

    /// <summary>The user of the session, as the SessionHost reports it.</summary>
    public string? UserName => Hello.UserName;

    /// <summary>The user is an administrator.</summary>
    public bool IsAdministrator => Hello.IsAdministrator;

    /// <summary>Completes when the connection ended, whatever the reason.</summary>
    public Task Closed => _closed.Task;

    /// <summary>True until the connection ended.</summary>
    public bool IsOpen => !_closed.Task.IsCompleted;

    /// <summary>Starts reading messages of the SessionHost.</summary>
    public void Start()
    {
        _ = Task.Run(ReadLoopAsync, CancellationToken.None);
    }

    /// <summary>Runs a process in the user's context.</summary>
    /// <param name="request">What to start; <see cref="ProcessLaunchRequest.OnOutput"/> receives the output while it arrives.</param>
    /// <param name="cancellationToken">Cancelling it kills the process tree in the session.</param>
    /// <returns>The outcome; <see cref="ErrorCodes.NoSession"/> when the connection is gone.</returns>
    public ValueTask<ExecutionResult> RunProcessAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var message = new SessionRunMessage(
            string.Empty,
            SessionRunKinds.Process,
            ToMilliseconds(request.Timeout),
            request.CaptureOutput,
            Process: new SessionProcessSpec(
                request.FileName,
                request.Arguments,
                request.EnvironmentVariables,
                request.WorkingDirectory,
                request.WaitForExit));
        return ExecuteAsync(message, request.OnOutput, cancellationToken);
    }

    /// <summary>Runs PowerShell in the user's context; the SessionHost finds the engine and prepares the wrapper.</summary>
    /// <param name="invocation">What to run.</param>
    /// <param name="cancellationToken">Cancelling it kills the engine's process tree in the session.</param>
    /// <returns>The outcome; <see cref="ErrorCodes.NoSession"/> when the connection is gone.</returns>
    public ValueTask<ExecutionResult> RunPowerShellAsync(PowerShellInvocation invocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        SessionPowerShellSpec spec;
        try
        {
            spec = new SessionPowerShellSpec(
                invocation.Source,
                invocation.Engine,
                SessionVariable.FromAll(invocation.Variables),
                invocation.Environment,
                invocation.Code,
                invocation.Script);
        }
        catch (ArgumentException exception)
        {
            return ValueTask.FromResult(ExecutionResult.Failure(ErrorCodes.InvalidVars, exception.Message));
        }

        var message = new SessionRunMessage(
            string.Empty,
            SessionRunKinds.PowerShell,
            ToMilliseconds(invocation.Timeout),
            invocation.CaptureOutput,
            PowerShell: spec);
        return ExecuteAsync(message, onOutput: null, cancellationToken);
    }

    /// <summary>Runs a built-in action of the SessionHost.</summary>
    /// <param name="name">The action name.</param>
    /// <param name="variables">The validated variables.</param>
    /// <param name="timeout">How long the action may take.</param>
    /// <param name="cancellationToken">Cancels the action.</param>
    /// <returns>The outcome; <see cref="ErrorCodes.NoSession"/> when the connection is gone.</returns>
    public ValueTask<ExecutionResult> RunBuiltinAsync(
        string name,
        IReadOnlyDictionary<string, object> variables,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(variables);

        SessionBuiltinSpec spec;
        try
        {
            spec = new SessionBuiltinSpec(name, SessionVariable.FromAll(variables));
        }
        catch (ArgumentException exception)
        {
            return ValueTask.FromResult(ExecutionResult.Failure(ErrorCodes.InvalidVars, exception.Message));
        }

        var message = new SessionRunMessage(string.Empty, SessionRunKinds.Builtin, ToMilliseconds(timeout), Builtin: spec);
        return ExecuteAsync(message, onOutput: null, cancellationToken);
    }

    /// <summary>Tells the SessionHost which user metrics to sample (replaces the previous subscription).</summary>
    /// <param name="metricIds">The ids; empty stops the sampling.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SubscribeMetricsAsync(IReadOnlyList<string> metricIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metricIds);
        return SendAsync(new SessionMetricsSubscribeMessage(metricIds), cancellationToken);
    }

    /// <summary>Shows a notification in the session.</summary>
    /// <param name="title">The title.</param>
    /// <param name="message">The text.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task NotifyAsync(string title, string message, CancellationToken cancellationToken)
    {
        return SendAsync(new SessionNotifyMessage(title, message), cancellationToken);
    }

    /// <summary>Tells the SessionHost what its tray icon shows (T310).</summary>
    /// <param name="state">The state.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SendTrayStateAsync(SessionTrayStateMessage state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        return SendAsync(state, cancellationToken);
    }

    /// <summary>Answers a <c>login_token_request</c> (T711).</summary>
    /// <param name="answer">The <c>login_token</c> message.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SendLoginTokenAsync(SessionLoginTokenMessage answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return SendAsync(answer, cancellationToken);
    }

    /// <summary>Asks the SessionHost for the monitor topology of its session (T727, D-054).</summary>
    /// <param name="timeout">How long to wait for the answer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="TimeoutException">The SessionHost did not answer in time.</exception>
    /// <exception cref="IOException">The connection ended before the answer arrived.</exception>
    public async Task<SessionQueryDisplaysResponseMessage> QueryDisplaysAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        SessionMessage answer = await RequestAsync(requestId => new SessionQueryDisplaysRequestMessage(requestId), timeout, cancellationToken).ConfigureAwait(false);
        return answer as SessionQueryDisplaysResponseMessage ?? throw new IOException("The session helper sent an unexpected answer to query_displays_request.");
    }

    /// <summary>Asks the SessionHost to validate or apply a display configuration (T727, D-054).</summary>
    /// <param name="monitors">The wanted monitors; the SessionHost maps them to its live outputs.</param>
    /// <param name="validateOnly">True only checks the configuration.</param>
    /// <param name="timeout">How long to wait for the answer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="TimeoutException">The SessionHost did not answer in time.</exception>
    /// <exception cref="IOException">The connection ended before the answer arrived.</exception>
    public async Task<SessionApplyDisplayConfigResponseMessage> ApplyDisplayConfigAsync(
        IReadOnlyList<DisplayMonitorConfig> monitors,
        bool validateOnly,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        SessionMessage answer = await RequestAsync(
            requestId => new SessionApplyDisplayConfigRequestMessage(requestId, monitors, validateOnly),
            timeout,
            cancellationToken).ConfigureAwait(false);
        return answer as SessionApplyDisplayConfigResponseMessage ?? throw new IOException("The session helper sent an unexpected answer to apply_display_config_request.");
    }

    /// <summary>Asks the SessionHost to find G-Helper and to read its configuration (T728, D-057).</summary>
    /// <param name="exePath">The path of the program from the agent settings; null finds it.</param>
    /// <param name="configPath">The path of the configuration file from the agent settings; null finds it.</param>
    /// <param name="timeout">How long to wait for the answer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="TimeoutException">The SessionHost did not answer in time.</exception>
    /// <exception cref="IOException">The connection ended before the answer arrived.</exception>
    public async Task<SessionQueryGHelperResponseMessage> QueryGHelperAsync(
        string? exePath,
        string? configPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        SessionMessage answer = await RequestAsync(
            requestId => new SessionQueryGHelperRequestMessage(requestId, exePath, configPath),
            timeout,
            cancellationToken).ConfigureAwait(false);
        return answer as SessionQueryGHelperResponseMessage ?? throw new IOException("The session helper sent an unexpected answer to query_ghelper_request.");
    }

    /// <summary>Asks the SessionHost to change the configuration of G-Helper and to restart it (T728, D-057).</summary>
    /// <param name="changes">The members to set; the value null removes a member.</param>
    /// <param name="exePath">The path of the program from the agent settings; null finds it.</param>
    /// <param name="configPath">The path of the configuration file from the agent settings; null finds it.</param>
    /// <param name="timeout">How long to wait for the answer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="TimeoutException">The SessionHost did not answer in time.</exception>
    /// <exception cref="IOException">The connection ended before the answer arrived.</exception>
    public async Task<SessionApplyGHelperResponseMessage> ApplyGHelperAsync(
        IReadOnlyDictionary<string, JsonElement> changes,
        string? exePath,
        string? configPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);

        SessionMessage answer = await RequestAsync(
            requestId => new SessionApplyGHelperRequestMessage(requestId, changes, exePath, configPath),
            timeout,
            cancellationToken).ConfigureAwait(false);
        return answer as SessionApplyGHelperResponseMessage ?? throw new IOException("The session helper sent an unexpected answer to apply_ghelper_request.");
    }

    /// <summary>Tells the SessionHost which global hotkeys to register (replaces the previous list, T708).</summary>
    /// <param name="hotkeys">The hotkeys; empty unregisters all.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that completes when the message was sent.</returns>
    public Task SendHotkeysAsync(IReadOnlyList<SessionHotkeyDefinition> hotkeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        return SendAsync(new SessionHotkeysMessage(hotkeys), cancellationToken);
    }

    /// <summary>Asks the SessionHost to end and closes the connection.</summary>
    /// <param name="reason">One of <see cref="SessionShutdownReasons"/>.</param>
    /// <returns>A task that completes when the connection is closed.</returns>
    public async Task ShutdownAsync(string reason)
    {
        try
        {
            await SendAsync(new SessionShutdownMessage(reason), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsConnectionFailure(exception))
        {
            // The peer is gone anyway.
        }

        await DrainAsync().ConfigureAwait(false);
        Close();
    }

    /// <summary>
    /// Closing a pipe can throw away what the peer has not read yet. On Windows the server waits (briefly) until the
    /// peer has read the last message, so that <c>shutdown</c> is not lost.
    /// </summary>
    private async Task DrainAsync()
    {
        if (_stream is not PipeStream pipe || !OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            await Task.Run(pipe.WaitForPipeDrain, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), _time).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The peer does not read, or is gone: close anyway.
        }
    }

    /// <summary>Closes the connection; waiting runs end with <see cref="ErrorCodes.NoSession"/>.</summary>
    public void Dispose()
    {
        Close();
        _writeGate.Dispose();
        _stop.Dispose();
    }

    private static long ToMilliseconds(TimeSpan timeout)
    {
        return timeout <= TimeSpan.Zero ? 0 : (long)timeout.TotalMilliseconds;
    }

    private static bool IsConnectionFailure(Exception exception)
    {
        return exception is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException;
    }

    private static ExecutionResult Gone()
    {
        return ExecutionResult.Failure(ErrorCodes.NoSession, "The session helper is not connected any more.");
    }

    private async ValueTask<ExecutionResult> ExecuteAsync(
        SessionRunMessage template,
        Action<ProcessOutputChunk>? onOutput,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new ExecutionResult(-1, string.Empty, string.Empty, ErrorCodes.Cancelled);
        }

        string runId = "r" + Interlocked.Increment(ref _runCounter).ToString(CultureInfo.InvariantCulture);
        var pending = new PendingRun(onOutput);
        _runs[runId] = pending;

        // The connection may have ended between the caller's check and the registration.
        if (!IsOpen)
        {
            _runs.TryRemove(runId, out _);
            return Gone();
        }

        try
        {
            await SendAsync(template with { RunId = runId }, _stopToken).ConfigureAwait(false);
        }
        catch (SessionProtocolException exception)
        {
            _runs.TryRemove(runId, out _);
            return ExecutionResult.Failure(ErrorCodes.Internal, exception.Message);
        }
        catch (Exception exception) when (IsConnectionFailure(exception))
        {
            _runs.TryRemove(runId, out _);
            return Gone();
        }

        using CancellationTokenRegistration registration = cancellationToken.Register(() => _ = CancelRunAsync(runId, pending));
        return await pending.Completion.Task.ConfigureAwait(false);
    }

    private async Task CancelRunAsync(string runId, PendingRun pending)
    {
        try
        {
            await SendAsync(new SessionCancelMessage(runId), _stopToken).ConfigureAwait(false);
            await Task.Delay(_cancelGrace, _time, _stopToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsConnectionFailure(exception) || exception is SessionProtocolException)
        {
            // The connection ended, which completes the run with no_session.
            return;
        }

        // The helper did not report the end of the run in time (it hangs, or the process tree cannot be killed).
        if (_runs.TryRemove(runId, out _))
        {
            pending.Completion.TrySetResult(new ExecutionResult(
                -1,
                string.Empty,
                "The session helper did not confirm the cancellation in time.",
                ErrorCodes.Cancelled));
        }
    }

    /// <summary>Sends a request that the SessionHost answers with one message carrying the same request id.</summary>
    private async Task<SessionMessage> RequestAsync(Func<string, SessionMessage> build, TimeSpan timeout, CancellationToken cancellationToken)
    {
        string requestId = Guid.NewGuid().ToString("N");
        var pending = new TaskCompletionSource<SessionMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[requestId] = pending;
        try
        {
            if (!IsOpen)
            {
                throw new IOException("The session helper is not connected.");
            }

            await SendAsync(build(requestId), cancellationToken).ConfigureAwait(false);
            return await pending.Task.WaitAsync(timeout, _time, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _requests.TryRemove(requestId, out _);
        }
    }

    private void CompleteRequest(string requestId, SessionMessage answer)
    {
        if (_requests.TryGetValue(requestId, out TaskCompletionSource<SessionMessage>? pending))
        {
            pending.TrySetResult(answer);
        }
    }

    private async Task SendAsync(SessionMessage message, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SessionFrameCodec.WriteAsync(_stream, message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _writeGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Disposed while writing; the connection is closed.
            }
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_stopToken.IsCancellationRequested)
            {
                SessionMessage? message = await SessionFrameCodec.ReadAsync(_stream, _stopToken).ConfigureAwait(false);
                if (message is null)
                {
                    return;
                }

                if (!Dispatch(message))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed on purpose.
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException or SessionProtocolException)
        {
            SessionLog.ConnectionFault(_logger, SessionId, exception.Message);
        }
        finally
        {
            Close();
        }
    }

    /// <summary>Handles one message of the SessionHost; false ends the connection.</summary>
    private bool Dispatch(SessionMessage message)
    {
        switch (message)
        {
            case SessionRunOutputMessage output:
                if (_runs.TryGetValue(output.RunId, out PendingRun? running))
                {
                    running.Deliver(output);
                }

                return true;
            case SessionRunResultMessage result:
                if (_runs.TryRemove(result.RunId, out PendingRun? finished))
                {
                    finished.Completion.TrySetResult(new ExecutionResult(
                        result.ExitCode,
                        result.StandardOutput,
                        result.StandardError,
                        result.ErrorCode,
                        result.OutputTruncated));
                }

                return true;
            case SessionMetricsStateMessage metrics:
                MetricsStateReceived?.Invoke(this, new SessionMetricsEventArgs(metrics));
                return true;
            case SessionMetricOptionsMessage metricOptions:
                _metricOptions = metricOptions.Options;
                MetricOptionsReceived?.Invoke(this, new SessionMetricOptionsEventArgs(metricOptions.Options));
                return true;
            case SessionEventMessage sessionEvent:
                EventReceived?.Invoke(this, new SessionHostEventArgs(sessionEvent));
                return true;
            case SessionSetPauseMessage setPause:
                PauseRequested?.Invoke(this, new SessionPauseRequestedEventArgs(setPause.Paused));
                return true;
            case SessionTrayUpdateActionMessage updateAction:
                TrayUpdateActionRequested?.Invoke(this, new SessionTrayUpdateActionEventArgs(updateAction.Action));
                return true;
            case SessionLoginTokenRequestMessage tokenRequest:
                LoginTokenRequested?.Invoke(this, new SessionLoginTokenRequestedEventArgs(tokenRequest.RequestId));
                return true;
            case SessionHotkeyStateMessage hotkeyState:
                HotkeyStateReceived?.Invoke(this, new SessionHotkeyStateEventArgs(hotkeyState));
                return true;
            case SessionQueryDisplaysResponseMessage displays:
                CompleteRequest(displays.RequestId, displays);
                return true;
            case SessionApplyDisplayConfigResponseMessage displayConfig:
                CompleteRequest(displayConfig.RequestId, displayConfig);
                return true;
            case SessionQueryGHelperResponseMessage ghelper:
                CompleteRequest(ghelper.RequestId, ghelper);
                return true;
            case SessionApplyGHelperResponseMessage ghelperConfig:
                CompleteRequest(ghelperConfig.RequestId, ghelperConfig);
                return true;
            case SessionShutdownMessage:
                return false;
            default:
                SessionLog.UnexpectedMessage(_logger, SessionId, message.GetType().Name);
                return true;
        }
    }

    private void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0)
        {
            return;
        }

        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        _stream.Dispose();
        foreach (string runId in _runs.Keys)
        {
            if (_runs.TryRemove(runId, out PendingRun? pending))
            {
                pending.Completion.TrySetResult(Gone());
            }
        }

        foreach (TaskCompletionSource<SessionMessage> pending in _requests.Values)
        {
            pending.TrySetException(new IOException("The session helper disconnected."));
        }

        _closed.TrySetResult();
    }

    private sealed class PendingRun
    {
        private readonly Action<ProcessOutputChunk>? _onOutput;

        public PendingRun(Action<ProcessOutputChunk>? onOutput)
        {
            _onOutput = onOutput;
        }

        public TaskCompletionSource<ExecutionResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Deliver(SessionRunOutputMessage message)
        {
            if (_onOutput is null)
            {
                return;
            }

            ProcessOutputSource source = message.Stream == SessionOutputStreams.StandardError
                ? ProcessOutputSource.StandardError
                : ProcessOutputSource.StandardOutput;
            var chunk = new ProcessOutputChunk(source, message.Text, DateTimeOffset.FromUnixTimeMilliseconds(message.Ts));
#pragma warning disable CA1031 // The receiver is a best-effort live view; it must not break the connection.
            try
            {
                _onOutput(chunk);
            }
            catch (Exception)
            {
                // Ignored on purpose.
            }
#pragma warning restore CA1031
        }
    }
}
