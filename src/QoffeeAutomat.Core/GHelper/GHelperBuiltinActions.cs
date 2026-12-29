using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// Adds the built-in action <c>ghelper.apply_profile</c> (<see cref="GHelperNames.ActionName"/>, PLAN.md S11, D-058, T728) to the actions of the
/// platform. It takes the id of a saved profile, never a path or a setting. While the provider is not <see cref="IGHelperProvider.Supported"/>
/// the action does not exist; without G-Helper on the PC it fails with a clear message. Every other action goes to the platform unchanged.
/// </summary>
public sealed class GHelperBuiltinActions : IBuiltinActionProvider
{
    private static readonly BuiltinActionDescriptor ApplyDescriptor = new(
        GHelperNames.ActionName,
        GHelperNames.ActionTitle,
        RunAsValues.System,
        [
            new ParameterDefinition(
                GHelperNames.Variable,
                ParameterTypes.Text,
                Required: true,
                Pattern: @"^[a-z][a-z0-9_]{0,62}$",
                MaxLength: 63,
                Description: "The id of the G-Helper profile to apply."),
        ],
        GHelperNames.ActionDescription);

    private readonly IBuiltinActionProvider _inner;
    private readonly IGHelperProfileController _profiles;
    private readonly IGHelperProvider _provider;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The actions of the platform.</param>
    /// <param name="profiles">Applies a profile.</param>
    /// <param name="provider">Tells whether this platform can work with G-Helper.</param>
    public GHelperBuiltinActions(IBuiltinActionProvider inner, IGHelperProfileController profiles, IGHelperProvider provider)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(provider);

        _inner = inner;
        _profiles = profiles;
        _provider = provider;
    }

    /// <inheritdoc />
    public IReadOnlyList<BuiltinActionDescriptor> Actions => _provider.Supported ? [.. _inner.Actions, ApplyDescriptor] : _inner.Actions;

    /// <inheritdoc />
    public async ValueTask<ExecutionResult> ExecuteAsync(
        string name,
        IReadOnlyDictionary<string, object> variables,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(name, GHelperNames.ActionName, StringComparison.Ordinal))
        {
            return await _inner.ExecuteAsync(name, variables, cancellationToken).ConfigureAwait(false);
        }

        if (!_provider.Supported)
        {
            return ExecutionResult.Failure(ErrorCodes.BadRequest, "This platform cannot work with G-Helper.");
        }

        string? profileId = BuiltinActionVariables.GetString(variables, GHelperNames.Variable);
        if (string.IsNullOrEmpty(profileId))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "Profile must name a G-Helper profile.");
        }

        return await _profiles.ApplyAsync(profileId, cancellationToken).ConfigureAwait(false);
    }
}
