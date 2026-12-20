using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Displays;

/// <summary>
/// Reads and changes the display topology of the interactive session (PLAN.md S11, D-054, T727). On Windows it is the CCD API of the
/// SessionHost of the logged-in user, reached through the session pipe; the simulated platform keeps a deterministic desktop in memory.
/// A platform without displays answers with <see cref="Supported"/> false.
/// </summary>
public interface IDisplayConfigProvider
{
    /// <summary>True when this platform can read and change the display configuration. It is false on platforms without the feature, not while nobody is logged in.</summary>
    bool Supported { get; }

    /// <summary>Reads the live topology.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>
    /// The monitors and <see cref="DisplayTopologySnapshot.Supported"/>; <c>Supported</c> is false while nobody can answer (for example no
    /// session helper is connected). The fields about the active profile and the pending confirmation are set by the engine.
    /// </returns>
    Task<DisplayTopologySnapshot> QueryAsync(CancellationToken cancellationToken);

    /// <summary>Checks or applies a topology.</summary>
    /// <param name="monitors">The wanted monitors; the provider maps them to the live outputs.</param>
    /// <param name="validateOnly">True only checks that the platform accepts the topology.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome; a failure carries a QoffeeLink error code such as <see cref="ErrorCodes.NoSession"/>.</returns>
    Task<ExecutionResult> ApplyAsync(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly, CancellationToken cancellationToken);
}

/// <summary>The provider of a platform that cannot change the display configuration (Linux for now).</summary>
public sealed class UnsupportedDisplayConfigProvider : IDisplayConfigProvider
{
    /// <summary>The one instance.</summary>
    public static readonly UnsupportedDisplayConfigProvider Instance = new();

    private UnsupportedDisplayConfigProvider()
    {
    }

    /// <inheritdoc />
    public bool Supported => false;

    /// <inheritdoc />
    public Task<DisplayTopologySnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(new DisplayTopologySnapshot([], null, false, null, Supported: false));
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyAsync(IReadOnlyList<DisplayMonitorConfig> monitors, bool validateOnly, CancellationToken cancellationToken)
    {
        return Task.FromResult(ExecutionResult.Failure(ErrorCodes.BadRequest, "This platform cannot change the display configuration."));
    }
}
