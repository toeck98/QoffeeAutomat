using System.Text.Json;
using QoffeeAutomat.Contracts.Api;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>What the platform knows about G-Helper right now.</summary>
/// <param name="Available">False while nobody can be asked, for example because no user is logged in; the other members are then the last known ones.</param>
/// <param name="Installed">Whether G-Helper was found.</param>
/// <param name="ManualPath">Whether a path is set in the agent settings.</param>
/// <param name="ProcessId">The process of G-Helper; null while it does not run.</param>
/// <param name="Source">How it was found, one of <see cref="GHelperSources"/>.</param>
/// <param name="ExePath">The path of the program.</param>
/// <param name="ConfigPath">The path of the configuration file.</param>
/// <param name="Config">The members of the configuration file; null when it cannot be read.</param>
/// <param name="Live">What can be changed without a restart.</param>
/// <param name="Message">What is wrong; null when nothing is.</param>
public sealed record GHelperSnapshot(
    bool Available,
    bool Installed,
    bool ManualPath,
    int? ProcessId,
    string? Source,
    string? ExePath,
    string? ConfigPath,
    IReadOnlyDictionary<string, JsonElement>? Config,
    GHelperLiveCapability Live,
    string? Message);

/// <summary>
/// Finds, reads and changes G-Helper (PLAN.md S11, D-058, T728). On Windows the SessionHost of the logged-in user works with the program and its
/// configuration, and the service talks to the firmware; the simulated platform keeps everything in memory.
/// </summary>
public interface IGHelperProvider
{
    /// <summary>True when this platform can work with G-Helper. It says nothing about whether G-Helper is installed.</summary>
    bool Supported { get; }

    /// <summary>Finds G-Helper and reads its configuration.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The state.</returns>
    Task<GHelperSnapshot> QueryAsync(CancellationToken cancellationToken);

    /// <summary>Stops G-Helper, merges members into its configuration file and starts it again.</summary>
    /// <param name="changes">The members to set; the value null removes a member.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome; a failure carries a QoffeeLink error code.</returns>
    Task<ExecutionResult> ApplyConfigAsync(IReadOnlyDictionary<string, JsonElement> changes, CancellationToken cancellationToken);

    /// <summary>Changes the hardware through its firmware, past G-Helper. Nothing is changed when one of the settings is not available.</summary>
    /// <param name="performanceMode">The performance mode, 0 to 2; null leaves it.</param>
    /// <param name="chargeLimitPercent">The charge limit; null leaves it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome; a failure carries a QoffeeLink error code.</returns>
    Task<ExecutionResult> ApplyLiveAsync(int? performanceMode, int? chargeLimitPercent, CancellationToken cancellationToken);
}

/// <summary>The provider of a platform without G-Helper (Linux).</summary>
public sealed class UnsupportedGHelperProvider : IGHelperProvider
{
    /// <summary>The one instance.</summary>
    public static readonly UnsupportedGHelperProvider Instance = new();

    private const string NotSupported = "G-Helper is only available on Windows.";

    private UnsupportedGHelperProvider()
    {
    }

    /// <inheritdoc />
    public bool Supported => false;

    /// <inheritdoc />
    public Task<GHelperSnapshot> QueryAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(new GHelperSnapshot(false, false, false, null, null, null, null, null, new GHelperLiveCapability(false, false, NotSupported), NotSupported));
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyConfigAsync(IReadOnlyDictionary<string, JsonElement> changes, CancellationToken cancellationToken)
    {
        return Task.FromResult(ExecutionResult.Failure(ErrorCodes.BadRequest, NotSupported));
    }

    /// <inheritdoc />
    public Task<ExecutionResult> ApplyLiveAsync(int? performanceMode, int? chargeLimitPercent, CancellationToken cancellationToken)
    {
        return Task.FromResult(ExecutionResult.Failure(ErrorCodes.BadRequest, NotSupported));
    }
}
