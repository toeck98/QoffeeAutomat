using Microsoft.Extensions.Logging;
using QoffeeAutomat.Contracts.Session;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Agent.Updates;

/// <summary>
/// The agent's side of the tray menu entries Check for updates and Install update (T726): the entries ask the same
/// <see cref="UpdateChecker"/> and <see cref="IAgentUpdater"/> that the API (<c>/api/v1/updates/check</c>, <c>/api/v1/updates/install</c>),
/// the action <c>agent.update</c> and Home Assistant use. The Windows platform decides who may ask (the active console session; an
/// administrator for the installation) before it calls this class.
/// </summary>
public sealed class AgentTrayUpdateActions : ITrayUpdateActions
{
    private readonly UpdateChecker _checker;
    private readonly IAgentUpdater _updater;
    private readonly UpdateOptions _options;
    private readonly ILogger<AgentTrayUpdateActions> _logger;

    /// <summary>Creates the actions.</summary>
    /// <param name="checker">Asks GitHub for the newest release.</param>
    /// <param name="updater">Installs it.</param>
    /// <param name="options">Tells whether the agent can update itself.</param>
    /// <param name="logger">The logger.</param>
    public AgentTrayUpdateActions(
        UpdateChecker checker,
        IAgentUpdater updater,
        UpdateOptions options,
        ILogger<AgentTrayUpdateActions> logger)
    {
        ArgumentNullException.ThrowIfNull(checker);
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _checker = checker;
        _updater = updater;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        if (!_options.Supported)
        {
            UpdateLog.TrayUpdateAction(_logger, SessionTrayUpdateActions.Check, "this agent cannot update itself on this platform.");
            return;
        }

        string? error = await _checker.CheckManuallyAsync(cancellationToken).ConfigureAwait(false);
        UpdateLog.TrayUpdateAction(_logger, SessionTrayUpdateActions.Check, error ?? "the check finished.");
    }

    /// <inheritdoc />
    public async Task InstallUpdateAsync(CancellationToken cancellationToken)
    {
        ExecutionResult result = await _updater.UpdateAsync(cancellationToken).ConfigureAwait(false);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string outcome = UpdateOutcomeText.Of(result);
            UpdateLog.TrayUpdateAction(_logger, SessionTrayUpdateActions.Install, outcome);
        }
    }
}
