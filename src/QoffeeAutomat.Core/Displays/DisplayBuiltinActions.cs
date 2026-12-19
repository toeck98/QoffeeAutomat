using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Contracts.Link;
using QoffeeAutomat.Core.Platform;

namespace QoffeeAutomat.Core.Displays;

/// <summary>
/// Adds the built-in action <c>display.apply_profile</c> (<see cref="DisplayNames.ActionName"/>, PLAN.md S11, D-054, T727) to the
/// actions of the platform. The action belongs to the agent, not to a platform: it applies a saved profile through the
/// <see cref="IDisplayProfileController"/>, which talks to the platform's <see cref="IDisplayConfigProvider"/>. While the provider is not
/// <see cref="IDisplayConfigProvider.Supported"/> the action does not exist. Every other action goes to the platform unchanged.
/// </summary>
public sealed class DisplayBuiltinActions : IBuiltinActionProvider
{
    private static readonly BuiltinActionDescriptor ApplyDescriptor = new(
        DisplayNames.ActionName,
        DisplayNames.ActionTitle,
        RunAsValues.System,
        [
            new ParameterDefinition(
                DisplayNames.Variable,
                ParameterTypes.Text,
                Required: true,
                Pattern: @"^[a-z][a-z0-9_]{0,62}$",
                MaxLength: 63,
                Description: "The id of the display profile to apply."),
        ],
        DisplayNames.ActionDescription);

    private readonly IBuiltinActionProvider _inner;
    private readonly IDisplayProfileController _displays;
    private readonly IDisplayConfigProvider _provider;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The actions of the platform.</param>
    /// <param name="displays">Applies a profile.</param>
    /// <param name="provider">Tells whether this platform can change displays.</param>
    public DisplayBuiltinActions(IBuiltinActionProvider inner, IDisplayProfileController displays, IDisplayConfigProvider provider)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(displays);
        ArgumentNullException.ThrowIfNull(provider);

        _inner = inner;
        _displays = displays;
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
        if (!string.Equals(name, DisplayNames.ActionName, StringComparison.Ordinal))
        {
            return await _inner.ExecuteAsync(name, variables, cancellationToken).ConfigureAwait(false);
        }

        if (!_provider.Supported)
        {
            return ExecutionResult.Failure(ErrorCodes.BadRequest, "This platform cannot change the display configuration.");
        }

        string? profileId = BuiltinActionVariables.GetString(variables, DisplayNames.Variable);
        if (string.IsNullOrEmpty(profileId))
        {
            return ExecutionResult.Failure(ErrorCodes.InvalidVars, "Profile must name a display profile.");
        }

        return await _displays.ApplyAsync(profileId, cancellationToken).ConfigureAwait(false);
    }
}
