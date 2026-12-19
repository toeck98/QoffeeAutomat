using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;
using QoffeeAutomat.Core.Updates;

namespace QoffeeAutomat.Agent.Updates;

/// <summary>What one look of the <see cref="AutoUpdateService"/> came to.</summary>
public enum AutoUpdateOutcome
{
    /// <summary>The self-update is not supported, the check is off or the setting "install updates automatically" is off; nothing was done.</summary>
    Disabled,

    /// <summary>No newer release is known; nothing to install.</summary>
    UpToDate,

    /// <summary>A newer release is known, but a command is running; the installation waits (a running command is never killed for an update).</summary>
    Deferred,

    /// <summary>This version was tried recently; the next attempt waits for <see cref="UpdateOptions.AutoInstallRetryBackoff"/>.</summary>
    BackedOff,

    /// <summary>The updater started the installer (or found the agent current already).</summary>
    Started,

    /// <summary>The updater refused or failed; it is tried again after the back-off.</summary>
    Failed,
}

/// <summary>
/// Installs a newer release without a click (T726). It acts only while the self-update is supported, the check for updates is on and the
/// setting <c>updates.autoInstall</c> is on. It looks when the <see cref="UpdateChecker"/> publishes a new status and then once a minute
/// (no network request: it only reads the status and the settings), and it installs only when no command run is active, so a running command
/// is never killed for an update; a deferred update is reported once and retried at the next look. A version that was tried is left alone
/// for <see cref="UpdateOptions.AutoInstallRetryBackoff"/>, so that a failing download does not repeat every minute. The installation is the same
/// <see cref="IAgentUpdater"/> that the action <c>agent.update</c>, the API and the tray use, with the same checksum and signature checks.
/// </summary>
public sealed class AutoUpdateService : BackgroundService
{
    private readonly IUpdateStatusSource _status;
    private readonly IUpdateSettingsSource _settings;
    private readonly IAgentUpdater _updater;
    private readonly Func<int> _activeRuns;
    private readonly UpdateOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AutoUpdateService> _logger;
    private readonly SemaphoreSlim _signal = new(0);

    private string? _deferredVersion;
    private string? _attemptedVersion;
    private DateTimeOffset _attemptedAt;

    /// <summary>Creates the service.</summary>
    /// <param name="status">Tells what the last check found and when that changes.</param>
    /// <param name="settings">The user's choices.</param>
    /// <param name="updater">Installs the release.</param>
    /// <param name="activeRuns">Gives the number of command runs that have not finished (running or waiting); the idle guard.</param>
    /// <param name="options">The fixed parameters.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public AutoUpdateService(
        IUpdateStatusSource status,
        IUpdateSettingsSource settings,
        IAgentUpdater updater,
        Func<int> activeRuns,
        UpdateOptions options,
        TimeProvider time,
        ILogger<AutoUpdateService> logger)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(activeRuns);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _status = status;
        _settings = settings;
        _updater = updater;
        _activeRuns = activeRuns;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>Looks once at the status, the settings and the running commands and installs the update when everything allows it.</summary>
    /// <param name="cancellationToken">Cancels the installation before the installer starts.</param>
    /// <returns>What the look came to.</returns>
    public async Task<AutoUpdateOutcome> TryInstallAsync(CancellationToken cancellationToken)
    {
        if (!_options.Supported || !_settings.CheckEnabled || !_settings.AutoInstall)
        {
            return AutoUpdateOutcome.Disabled;
        }

        UpdateStatus status = _status.Current;
        if (!UpdateAvailability.IsNewer(status))
        {
            return AutoUpdateOutcome.UpToDate;
        }

        string version = status.LatestVersion!;
        if (string.Equals(_attemptedVersion, version, StringComparison.Ordinal)
            && _time.GetUtcNow() - _attemptedAt < _options.AutoInstallRetryBackoff)
        {
            return AutoUpdateOutcome.BackedOff;
        }

        int active = _activeRuns();
        if (active > 0)
        {
            if (!string.Equals(_deferredVersion, version, StringComparison.Ordinal))
            {
                _deferredVersion = version;
                UpdateLog.AutoUpdateDeferred(_logger, version, active);
            }

            return AutoUpdateOutcome.Deferred;
        }

        _deferredVersion = null;
        _attemptedVersion = version;
        _attemptedAt = _time.GetUtcNow();
        UpdateLog.AutoUpdateStarting(_logger, version);

        ExecutionResult result;
        try
        {
            result = await _updater.UpdateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Whatever the updater throws, the agent keeps running and tries again after the back-off.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            result = ExecutionResult.Failure(ErrorCodes.Internal, exception.Message);
        }

        if (result.Succeeded)
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                string outcome = UpdateOutcomeText.Of(result);
                UpdateLog.AutoUpdateStarted(_logger, version, outcome);
            }

            return AutoUpdateOutcome.Started;
        }

        if (_logger.IsEnabled(LogLevel.Warning))
        {
            string outcome = UpdateOutcomeText.Of(result);
            UpdateLog.AutoUpdateFailed(_logger, version, outcome, _options.AutoInstallRetryBackoff);
        }

        return AutoUpdateOutcome.Failed;
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        _signal.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Supported)
        {
            return;
        }

        _status.Changed += OnStatusChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                _ = await TryInstallAsync(stoppingToken).ConfigureAwait(false);
                await WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The agent stops.
        }
        finally
        {
            _status.Changed -= OnStatusChanged;
        }
    }

    private async Task WaitAsync(CancellationToken stoppingToken)
    {
        using var interval = new CancellationTokenSource(_options.AutoInstallPollInterval, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, interval.Token);
        try
        {
            await _signal.WaitAsync(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // The interval elapsed: look again.
        }

        // Several changes in a row are one look.
        while (await _signal.WaitAsync(TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false))
        {
            // Drained.
        }
    }

    private void OnStatusChanged(object? sender, EventArgs e)
    {
        try
        {
            _ = _signal.Release();
        }
        catch (ObjectDisposedException)
        {
            // The service ended; nobody waits for the signal any more.
        }
    }
}

/// <summary>The text of the outcome of an <see cref="IAgentUpdater"/> run, for the log and the answers of the API.</summary>
public static class UpdateOutcomeText
{
    /// <summary>Returns the message of a result: the success message, or the reason of the failure.</summary>
    /// <param name="result">The result of <see cref="IAgentUpdater.UpdateAsync"/>.</param>
    /// <returns>The message; never empty.</returns>
    public static string Of(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        string text = result.Succeeded ? result.StandardOutput : result.StandardError;
        return string.IsNullOrWhiteSpace(text) ? (result.Succeeded ? "The update was started." : "The update failed.") : text;
    }
}
